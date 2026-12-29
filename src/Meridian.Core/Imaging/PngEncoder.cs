using System.IO.Compression;

namespace Meridian.Core.Imaging;

/// <summary>Tiny dependency-free PNG writer (8-bit RGBA) used where a WPF encoder is not available, e.g. to embed barcodes in SVG.</summary>
public static class PngEncoder
{
    private static readonly uint[] CrcTable = BuildTable();

    /// <param name="bgra">Straight (non-premultiplied) BGRA pixels, row-major, no padding.</param>
    public static byte[] EncodeBgra(int width, int height, byte[] bgra)
    {
        if (width < 1 || height < 1 || bgra.Length != checked(width * height * 4)) throw new ArgumentException("The pixel data does not match the image size.");
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[width * 4 + 1];   // filter byte 0 (none) + RGBA
            for (var y = 0; y < height; y++)
            {
                var src = y * width * 4;
                for (var x = 0; x < width; x++, src += 4)
                {
                    row[1 + x * 4] = bgra[src + 2];
                    row[2 + x * 4] = bgra[src + 1];
                    row[3 + x * 4] = bgra[src];
                    row[4 + x * 4] = bgra[src + 3];
                }
                z.Write(row, 0, row.Length);
            }
        }

        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var header = new byte[13];
        WriteBe(header, 0, (uint)width); WriteBe(header, 4, (uint)height);
        header[8] = 8; header[9] = 6; header[10] = 0; header[11] = 0; header[12] = 0;   // 8-bit, RGBA, deflate, adaptive filter, no interlace
        Chunk(ms, "IHDR", header);
        Chunk(ms, "IDAT", raw.ToArray());
        Chunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; WriteBe(len, 0, (uint)data.Length);
        s.Write(len);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = 0xFFFFFFFFu;
        foreach (var b in typeBytes) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        var crcBytes = new byte[4]; WriteBe(crcBytes, 0, crc ^ 0xFFFFFFFFu);
        s.Write(crcBytes);
    }

    private static void WriteBe(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24); buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8); buffer[offset + 3] = (byte)value;
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
