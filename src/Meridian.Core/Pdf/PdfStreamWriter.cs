using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Meridian.Core.Pdf;

/// <summary>
/// Writes a multi-page PDF (1.4) one page at a time straight to a stream, so a 5,000-card batch never holds all pages in memory.
/// Every page is exactly the requested physical size (millimetres converted to PDF points, 1/72 inch) and holds one full-page
/// raster image, so what is printed from the PDF matches the card at the exported resolution. No external library is used.
/// </summary>
public sealed class PdfStreamWriter : IDisposable
{
    public const double PointsPerMm = 72.0 / 25.4;

    private readonly Stream _out;
    private readonly bool _leaveOpen;
    private readonly string _title;
    private readonly List<long> _offsets = new() { 0, 0, 0, 0 };   // index = object number; 0..3 are filled in at the end
    private readonly List<int> _pages = new();
    private long _position;
    private bool _finished;
    private bool _damaged;

    public PdfStreamWriter(Stream output, string title = "Meridian cards", bool leaveOpen = false)
    {
        _out = output;
        _leaveOpen = leaveOpen;
        _title = title;
        WriteRaw("%PDF-1.4\n");
        WriteBytes(new byte[] { (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n' });   // marks the file as binary
    }

    public int PageCount => _pages.Count;

    /// <summary>Adds a page showing a packed 24-bit RGB image scaled to cover the whole page (Flate-compressed, lossless).</summary>
    public void AddRgbPage(double widthMm, double heightMm, int pixelWidth, int pixelHeight, ReadOnlySpan<byte> rgb)
    {
        CheckPageArgs(widthMm, heightMm, pixelWidth, pixelHeight);
        if (rgb.Length != checked(pixelWidth * pixelHeight * 3)) throw new ArgumentException("The pixel data does not match the image size.", nameof(rgb));
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(rgb);
        WritePage(widthMm, heightMm, pixelWidth, pixelHeight, compressed.ToArray(), "FlateDecode");
    }

    /// <summary>
    /// Adds a page from BGRA pixels (as produced by the renderer). Transparent pixels are composited onto white because PDF
    /// pages here are opaque; conversion happens row by row so no second full-size copy is made.
    /// </summary>
    public void AddBgraPage(double widthMm, double heightMm, int pixelWidth, int pixelHeight, byte[] bgra)
    {
        CheckPageArgs(widthMm, heightMm, pixelWidth, pixelHeight);
        if (bgra.Length != checked(pixelWidth * pixelHeight * 4)) throw new ArgumentException("The pixel data does not match the image size.", nameof(bgra));
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[pixelWidth * 3];
            for (var y = 0; y < pixelHeight; y++)
            {
                var src = y * pixelWidth * 4;
                for (var x = 0; x < pixelWidth; x++)
                {
                    var b = bgra[src]; var g = bgra[src + 1]; var r = bgra[src + 2]; var a = bgra[src + 3];
                    if (a != 255)
                    {
                        // The renderer's pixels are premultiplied, so white shows through as (255 - a).
                        r = (byte)Math.Min(255, r + (255 - a));
                        g = (byte)Math.Min(255, g + (255 - a));
                        b = (byte)Math.Min(255, b + (255 - a));
                    }
                    row[x * 3] = r; row[x * 3 + 1] = g; row[x * 3 + 2] = b;
                    src += 4;
                }
                z.Write(row, 0, row.Length);
            }
        }
        WritePage(widthMm, heightMm, pixelWidth, pixelHeight, compressed.ToArray(), "FlateDecode");
    }

    /// <summary>Adds a page from an existing baseline JPEG file's bytes (embedded unchanged).</summary>
    public void AddJpegPage(double widthMm, double heightMm, int pixelWidth, int pixelHeight, byte[] jpeg)
    {
        CheckPageArgs(widthMm, heightMm, pixelWidth, pixelHeight);
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) throw new ArgumentException("The data is not a JPEG image.", nameof(jpeg));
        WritePage(widthMm, heightMm, pixelWidth, pixelHeight, jpeg, "DCTDecode");
    }

    /// <summary>Writes the page tree, catalog and cross-reference table. The stream is not usable as a PDF before this is called.</summary>
    public void Finish()
    {
        if (_finished) return;
        if (_damaged) throw new IOException("A page was only partly written and could not be removed, so this PDF cannot be completed.");
        if (_pages.Count == 0) throw new InvalidOperationException("A PDF needs at least one page.");
        _finished = true;

        _offsets[2] = _position;
        var kids = string.Join(" ", _pages.Select(p => $"{p} 0 R"));
        WriteRaw($"2 0 obj\n<< /Type /Pages /Kids [{kids}] /Count {_pages.Count} >>\nendobj\n");

        _offsets[1] = _position;
        WriteRaw("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        _offsets[3] = _position;
        var date = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        WriteRaw($"3 0 obj\n<< /Title ({Escape(_title)}) /Producer (Meridian) /CreationDate (D:{date}Z) >>\nendobj\n");

        var xrefStart = _position;
        var count = _offsets.Count;
        var sb = new StringBuilder();
        sb.Append("xref\n0 ").Append(count).Append('\n');
        sb.Append("0000000000 65535 f \n");
        for (var i = 1; i < count; i++) sb.Append(_offsets[i].ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(count).Append(" /Root 1 0 R /Info 3 0 R >>\nstartxref\n").Append(xrefStart.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF\n");
        WriteRaw(sb.ToString());
        _out.Flush();
    }

    public void Dispose()
    {
        if (!_leaveOpen) _out.Dispose();
    }

    // ---------- internals ----------

    private static void CheckPageArgs(double widthMm, double heightMm, int pw, int ph)
    {
        if (widthMm <= 0 || heightMm <= 0 || widthMm > 5000 || heightMm > 5000) throw new ArgumentOutOfRangeException(nameof(widthMm), "The page size is not supported.");
        if (pw < 1 || ph < 1) throw new ArgumentOutOfRangeException(nameof(pw), "The image must have at least one pixel.");
    }

    // a page that cannot be written completely is removed again, so the pages before it can still be saved
    private void WritePage(double widthMm, double heightMm, int pw, int ph, byte[] imageData, string filter)
    {
        if (_damaged) throw new IOException("This PDF is damaged by an earlier write failure.");
        var start = _position;
        var objects = _offsets.Count;
        var pages = _pages.Count;
        try { WritePageObjects(widthMm, heightMm, pw, ph, imageData, filter); }
        catch (IOException)
        {
            _offsets.RemoveRange(objects, _offsets.Count - objects);
            _pages.RemoveRange(pages, _pages.Count - pages);
            _position = start;
            try
            {
                if (_out.CanSeek) { _out.SetLength(start); _out.Position = start; }
                else _damaged = true;
            }
            catch (IOException) { _damaged = true; }
            throw;
        }
    }

    private void WritePageObjects(double widthMm, double heightMm, int pw, int ph, byte[] imageData, string filter)
    {
        if (_finished) throw new InvalidOperationException("The PDF is already finished.");
        var wPt = Fmt(widthMm * PointsPerMm);
        var hPt = Fmt(heightMm * PointsPerMm);

        var imageObj = _offsets.Count;           // image, then content, then page
        var contentObj = imageObj + 1;
        var pageObj = imageObj + 2;

        _offsets.Add(_position);
        WriteRaw($"{imageObj} 0 obj\n<< /Type /XObject /Subtype /Image /Width {pw} /Height {ph} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /{filter} /Length {imageData.Length} >>\nstream\n");
        WriteBytes(imageData);
        WriteRaw("\nendstream\nendobj\n");

        var content = $"q {wPt} 0 0 {hPt} 0 0 cm /Im0 Do Q\n";
        _offsets.Add(_position);
        WriteRaw($"{contentObj} 0 obj\n<< /Length {content.Length} >>\nstream\n{content}endstream\nendobj\n");

        _offsets.Add(_position);
        WriteRaw($"{pageObj} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {wPt} {hPt}] /Resources << /XObject << /Im0 {imageObj} 0 R >> >> /Contents {contentObj} 0 R >>\nendobj\n");
        _pages.Add(pageObj);
    }

    private static string Fmt(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Escape(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            if (c is '(' or ')' or '\\') sb.Append('\\').Append(c);
            else if (c < 32 || c > 126) sb.Append('?');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private void WriteRaw(string text) => WriteBytes(Encoding.Latin1.GetBytes(text));

    private void WriteBytes(byte[] data)
    {
        _out.Write(data, 0, data.Length);
        _position += data.Length;
    }
}
