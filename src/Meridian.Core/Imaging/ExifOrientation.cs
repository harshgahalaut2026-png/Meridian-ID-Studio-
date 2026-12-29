using System.Buffers.Binary;

namespace Meridian.Core.Imaging;

/// <summary>Reads the EXIF orientation tag (1-8) of a JPEG. Anything missing or malformed counts as 1 (upright).</summary>
public static class ExifOrientation
{
    public static int Read(ReadOnlySpan<byte> d)
    {
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return 1;
        var i = 2;
        while (i + 4 <= d.Length && d[i] == 0xFF)
        {
            var marker = d[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker is 0xDA or 0xD9) break;   // picture data starts: no more headers
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD8) { i += 2; continue; }
            var length = BinaryPrimitives.ReadUInt16BigEndian(d[(i + 2)..]);
            if (length < 2 || i + 2 + length > d.Length) break;
            var segment = d.Slice(i + 4, length - 2);
            if (marker == 0xE1 && segment.Length >= 14 && segment[..6].SequenceEqual("Exif\0\0"u8))
                return FromTiff(segment[6..]);
            i += 2 + length;
        }
        return 1;
    }

    /// <summary>True when the upright picture has width and height exchanged.</summary>
    public static bool SwapsAxes(int orientation) => orientation is >= 5 and <= 8;

    private static int FromTiff(ReadOnlySpan<byte> t)
    {
        if (t.Length < 8) return 1;
        bool little;
        if (t[0] == 'I' && t[1] == 'I') little = true;
        else if (t[0] == 'M' && t[1] == 'M') little = false;
        else return 1;

        static ushort U16(ReadOnlySpan<byte> s, bool le) => le ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
        static uint U32(ReadOnlySpan<byte> s, bool le) => le ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);

        var ifd = U32(t[4..], little);
        if (ifd > (uint)t.Length - 2) return 1;
        var offset = (int)ifd;
        var count = U16(t[offset..], little);
        for (var n = 0; n < count; n++)
        {
            var entry = offset + 2 + n * 12;
            if (entry + 12 > t.Length) break;
            if (U16(t[entry..], little) != 0x0112) continue;
            var value = U16(t[(entry + 8)..], little);
            return value is >= 1 and <= 8 ? value : 1;
        }
        return 1;
    }
}
