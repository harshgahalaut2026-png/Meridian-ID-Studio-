using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Imaging;
using Meridian.Core.Pdf;
using Meridian.Core.Rendering;
using Xunit;

namespace Meridian.Tests;

/// <summary>Renderer that returns deterministic fake pixels/bytes so the export pipeline can be tested without WPF.</summary>
internal sealed class FullFakeRenderer : ICardImageRenderer
{
    public int Pixels { get; set; } = 8;
    public int Calls { get; private set; }
    public Func<int, Exception?>? Failure { get; set; }

    private void Gate(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Calls++;
        var failure = Failure?.Invoke(Calls);
        if (failure is not null) throw failure;
    }

    public Task<byte[]> RenderPngAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default)
    { Gate(ct); return Task.FromResult(Encoding.ASCII.GetBytes($"PNG|{side}|{dpi}")); }

    public Task<byte[]> RenderTransparentPngAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default)
    { Gate(ct); return Task.FromResult(Encoding.ASCII.GetBytes($"TPNG|{side}|{dpi}")); }

    public Task<byte[]> RenderJpegAsync(CardDesign design, CardSide side, int dpi, bool strict, int quality, CancellationToken ct = default)
    { Gate(ct); return Task.FromResult(Encoding.ASCII.GetBytes($"JPG|{side}|{dpi}|{quality}")); }

    public Task<RawImage> RenderRawAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default)
    {
        Gate(ct);
        var px = new byte[Pixels * Pixels * 4];
        for (var i = 0; i < px.Length; i += 4) { px[i] = 10; px[i + 1] = 20; px[i + 2] = 30; px[i + 3] = 255; }
        return Task.FromResult(new RawImage(Pixels, Pixels, px));
    }
}

public class PdfStreamWriterTests
{
    private static string Latin1(byte[] b) => Encoding.Latin1.GetString(b);

    private static byte[] RgbImage(int w, int h)
    {
        var rgb = new byte[w * h * 3];
        for (var i = 0; i < rgb.Length; i++) rgb[i] = (byte)(i * 7);
        return rgb;
    }

    [Fact]
    public void A_page_has_exactly_the_physical_size_in_points()
    {
        using var ms = new MemoryStream();
        using (var pdf = new PdfStreamWriter(ms, leaveOpen: true))
        {
            pdf.AddRgbPage(85.6, 53.98, 4, 3, RgbImage(4, 3));
            pdf.Finish();
        }
        var text = Latin1(ms.ToArray());
        Assert.StartsWith("%PDF-1.4", text);
        Assert.EndsWith("%%EOF\n", text);
        var m = Regex.Match(text, @"/MediaBox \[0 0 ([\d.]+) ([\d.]+)\]");
        Assert.True(m.Success);
        Assert.Equal(85.6 * 72 / 25.4, double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 1);
        Assert.Equal(53.98 * 72 / 25.4, double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), 1);
    }

    [Fact]
    public void Multiple_pages_are_counted_and_every_xref_offset_points_at_its_object()
    {
        using var ms = new MemoryStream();
        using (var pdf = new PdfStreamWriter(ms, "Test", leaveOpen: true))
        {
            for (var i = 0; i < 3; i++) pdf.AddRgbPage(50, 30, 2, 2, RgbImage(2, 2));
            Assert.Equal(3, pdf.PageCount);
            pdf.Finish();
            pdf.Finish();   // second call is harmless
        }
        var bytes = ms.ToArray();
        var text = Latin1(bytes);
        Assert.Contains("/Count 3", text);
        Assert.Equal(3, Regex.Matches(text, @"/Type /Page /Parent").Count);

        var startxref = long.Parse(Regex.Match(text, @"startxref\n(\d+)\n").Groups[1].Value);
        Assert.StartsWith("xref", text[(int)startxref..]);
        var entries = Regex.Matches(text[(int)startxref..], @"(\d{10}) 00000 n ");
        Assert.True(entries.Count >= 12);   // catalog, tree, info + 3 x (image, content, page)
        for (var i = 0; i < entries.Count; i++)
        {
            var offset = int.Parse(entries[i].Groups[1].Value);
            Assert.StartsWith($"{i + 1} 0 obj", text[offset..]);
        }
    }

    [Fact]
    public void The_embedded_image_data_round_trips_through_Flate()
    {
        var rgb = RgbImage(5, 4);
        using var ms = new MemoryStream();
        using (var pdf = new PdfStreamWriter(ms, leaveOpen: true))
        {
            pdf.AddRgbPage(40, 30, 5, 4, rgb);
            pdf.Finish();
        }
        var bytes = ms.ToArray();
        var text = Latin1(bytes);
        var m = Regex.Match(text, @"/Filter /FlateDecode /Length (\d+) >>\nstream\n");
        Assert.True(m.Success);
        var start = m.Index + m.Length;
        var data = bytes[start..(start + int.Parse(m.Groups[1].Value))];
        using var z = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var outStream = new MemoryStream();
        z.CopyTo(outStream);
        Assert.Equal(rgb, outStream.ToArray());
    }

    [Fact]
    public void Transparent_pixels_are_composited_onto_white()
    {
        // premultiplied BGRA: fully transparent pixel -> white page, opaque pixel keeps its colour
        var bgra = new byte[] { 0, 0, 0, 0, 10, 20, 30, 255 };
        using var ms = new MemoryStream();
        using (var pdf = new PdfStreamWriter(ms, leaveOpen: true))
        {
            pdf.AddBgraPage(20, 10, 2, 1, bgra);
            pdf.Finish();
        }
        var bytes = ms.ToArray();
        var text = Latin1(bytes);
        var m = Regex.Match(text, @"/Filter /FlateDecode /Length (\d+) >>\nstream\n");
        var start = m.Index + m.Length;
        using var z = new ZLibStream(new MemoryStream(bytes[start..(start + int.Parse(m.Groups[1].Value))]), CompressionMode.Decompress);
        using var o = new MemoryStream();
        z.CopyTo(o);
        Assert.Equal(new byte[] { 255, 255, 255, 30, 20, 10 }, o.ToArray());
    }

    [Fact]
    public void Invalid_input_is_rejected_with_clear_exceptions()
    {
        using var ms = new MemoryStream();
        using var pdf = new PdfStreamWriter(ms, leaveOpen: true);
        Assert.Throws<InvalidOperationException>(() => pdf.Finish());                                   // no pages
        Assert.Throws<ArgumentException>(() => pdf.AddRgbPage(50, 30, 2, 2, new byte[5]));              // wrong data length
        Assert.Throws<ArgumentException>(() => pdf.AddBgraPage(50, 30, 2, 2, new byte[5]));
        Assert.Throws<ArgumentOutOfRangeException>(() => pdf.AddRgbPage(0, 30, 2, 2, RgbImage(2, 2)));   // zero width
        Assert.Throws<ArgumentException>(() => pdf.AddJpegPage(50, 30, 2, 2, new byte[] { 1, 2, 3, 4 })); // not a JPEG
    }

    [Fact]
    public void A_jpeg_page_embeds_the_bytes_unchanged_with_DCTDecode()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9 };
        using var ms = new MemoryStream();
        using (var pdf = new PdfStreamWriter(ms, leaveOpen: true))
        {
            pdf.AddJpegPage(50, 30, 2, 2, jpeg);
            pdf.Finish();
        }
        var text = Latin1(ms.ToArray());
        Assert.Contains("/Filter /DCTDecode", text);
        Assert.Contains(Latin1(jpeg), text);
    }

    [Fact]
    public void Pages_can_be_added_after_a_previous_page_without_buffering_the_file()
    {
        // the writer must stream: bytes appear in the stream before Finish is called
        using var ms = new MemoryStream();
        using var pdf = new PdfStreamWriter(ms, leaveOpen: true);
        var before = ms.Length;
        pdf.AddRgbPage(50, 30, 2, 2, RgbImage(2, 2));
        Assert.True(ms.Length > before + 100);
    }
}

public class PngEncoderTests
{
    [Fact]
    public void Encoded_png_has_valid_signature_header_and_crc_and_round_trips_pixels()
    {
        var bgra = new byte[] { 1, 2, 3, 255, 4, 5, 6, 128 };   // 2x1
        var png = PngEncoder.EncodeBgra(2, 1, bgra);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);

        // walk the chunks, verify every CRC, collect IDAT
        var pos = 8;
        var idat = new MemoryStream();
        var types = new List<string>();
        while (pos < png.Length)
        {
            var len = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
            var type = Encoding.ASCII.GetString(png, pos + 4, 4);
            types.Add(type);
            var crcExpected = Crc32(png.AsSpan(pos + 4, 4 + len));
            var crcStored = ((uint)png[pos + 8 + len] << 24) | ((uint)png[pos + 9 + len] << 16) | ((uint)png[pos + 10 + len] << 8) | png[pos + 11 + len];
            Assert.Equal(crcExpected, crcStored);
            if (type == "IHDR")
            {
                Assert.Equal(2, (png[pos + 8] << 24) | (png[pos + 9] << 16) | (png[pos + 10] << 8) | png[pos + 11]);
                Assert.Equal(1, (png[pos + 12] << 24) | (png[pos + 13] << 16) | (png[pos + 14] << 8) | png[pos + 15]);
            }
            if (type == "IDAT") idat.Write(png, pos + 8, len);
            pos += 12 + len;
        }
        Assert.Equal(new[] { "IHDR", "IDAT", "IEND" }, types);

        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        Assert.Equal(new byte[] { 0, 3, 2, 1, 255, 6, 5, 4, 128 }, raw.ToArray());   // filter byte + RGBA
    }

    [Fact]
    public void Wrong_pixel_count_is_rejected() => Assert.Throws<ArgumentException>(() => PngEncoder.EncodeBgra(2, 2, new byte[4]));

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }
}

public class ExportCardSinkTests
{
    private static CardDesign Design() => CardTestData.Design(CardTestData.Text("hello"));
    private static CardDesign DesignWithBack() => CardTestData.WithBack(Design(), CardTestData.Text("back"));
    private static ExportCardSink Sink(FullFakeRenderer r, TempDir dir, CardOutputOptions options) =>
        new(r, options, i => $"person{i + 1}", new ZXingBarcodeService());

    [Theory]
    [InlineData(CardImageFormat.Png, ".png", "PNG|Front|300")]
    [InlineData(CardImageFormat.Jpeg, ".jpg", "JPG|Front|300|85")]
    [InlineData(CardImageFormat.Svg, ".svg", "<svg")]
    public async Task Single_image_formats_write_one_named_file_per_card(CardImageFormat format, string ext, string expectedContent)
    {
        using var dir = new TempDir();
        using var sink = Sink(new FullFakeRenderer(), dir, new CardOutputOptions(dir.Path, format, JpegQuality: 85));
        await sink.WriteAsync(CardTestData.Card(Design(), 0), CancellationToken.None);
        var file = dir.File("person1" + ext);
        Assert.True(File.Exists(file));
        Assert.Contains(expectedContent, File.ReadAllText(file));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.part"));
        Assert.Equal(new[] { file }, sink.WrittenFiles);
    }

    [Fact]
    public async Task Transparent_png_uses_the_transparent_renderer_path()
    {
        using var dir = new TempDir();
        using var sink = Sink(new FullFakeRenderer(), dir, new CardOutputOptions(dir.Path, CardImageFormat.Png, TransparentBackground: true));
        await sink.WriteAsync(CardTestData.Card(Design()), CancellationToken.None);
        Assert.StartsWith("TPNG", File.ReadAllText(dir.File("person1.png")));
    }

    [Fact]
    public async Task Front_and_back_get_suffixes_and_a_blank_back_is_skipped()
    {
        using var dir = new TempDir();
        using var sink = Sink(new FullFakeRenderer(), dir, new CardOutputOptions(dir.Path, CardImageFormat.Png, Sides: ExportSides.FrontAndBack));
        await sink.WriteAsync(CardTestData.Card(DesignWithBack(), 0), CancellationToken.None);
        await sink.WriteAsync(CardTestData.Card(Design(), 1), CancellationToken.None);
        Assert.True(File.Exists(dir.File("person1_front.png")));
        Assert.True(File.Exists(dir.File("person1_back.png")));
        Assert.True(File.Exists(dir.File("person2.png")));
        Assert.False(File.Exists(dir.File("person2_back.png")));
    }

    [Fact]
    public async Task A_failure_on_the_second_side_leaves_no_partial_files()
    {
        using var dir = new TempDir();
        var renderer = new FullFakeRenderer { Failure = n => n == 2 ? new CardRenderException("boom") : null };
        using var sink = Sink(renderer, dir, new CardOutputOptions(dir.Path, CardImageFormat.Png, Sides: ExportSides.FrontAndBack));
        await Assert.ThrowsAsync<CardRenderException>(() => sink.WriteAsync(CardTestData.Card(DesignWithBack()), CancellationToken.None));
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task Combined_pdf_collects_every_card_front_and_back_into_one_file()
    {
        using var dir = new TempDir();
        using var sink = Sink(new FullFakeRenderer(), dir, new CardOutputOptions(dir.Path, CardImageFormat.Pdf, Sides: ExportSides.FrontAndBack, CombinedPdfName: "batch"));
        await sink.WriteAsync(CardTestData.Card(DesignWithBack(), 0), CancellationToken.None);
        await sink.WriteAsync(CardTestData.Card(Design(), 1), CancellationToken.None);
        Assert.Empty(sink.WrittenFiles);   // not finished yet
        await sink.CompleteAsync();

        var file = dir.File("batch.pdf");
        Assert.Equal(new[] { file }, sink.WrittenFiles);
        Assert.Empty(Directory.GetFiles(dir.Path, "*.part"));
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(file));
        Assert.Contains("/Count 3", text);   // card 1 front+back, card 2 front
        // CR80 page size
        Assert.Matches(@"/MediaBox \[0 0 242\.\d+ 153\.\d+\]", text);
    }

    [Fact]
    public async Task Separate_pdfs_are_written_one_per_record()
    {
        using var dir = new TempDir();
        using var sink = Sink(new FullFakeRenderer(), dir, new CardOutputOptions(dir.Path, CardImageFormat.Pdf, CombinePdf: false));
        await sink.WriteAsync(CardTestData.Card(Design(), 0), CancellationToken.None);
        await sink.WriteAsync(CardTestData.Card(Design(), 1), CancellationToken.None);
        Assert.True(File.Exists(dir.File("person1.pdf")));
        Assert.True(File.Exists(dir.File("person2.pdf")));
    }

    [Fact]
    public async Task Completing_after_a_cancelled_run_still_produces_a_valid_pdf_of_the_finished_cards()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        using var sink = Sink(new FullFakeRenderer(), dir, new CardOutputOptions(dir.Path, CardImageFormat.Pdf));
        await sink.WriteAsync(CardTestData.Card(Design(), 0), cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sink.WriteAsync(CardTestData.Card(Design(), 1), cts.Token));
        await sink.CompleteAsync();
        Assert.Contains("/Count 1", Encoding.Latin1.GetString(File.ReadAllBytes(dir.File("cards.pdf"))));
    }

    [Fact]
    public async Task A_combined_pdf_with_no_pages_creates_no_file()
    {
        using var dir = new TempDir();
        using var sink = Sink(new FullFakeRenderer(), dir, new CardOutputOptions(dir.Path, CardImageFormat.Pdf));
        await sink.CompleteAsync();
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task A_second_run_does_not_overwrite_an_existing_combined_pdf_unless_asked()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("cards.pdf"), "old");
        using var sink = Sink(new FullFakeRenderer(), dir, new CardOutputOptions(dir.Path, CardImageFormat.Pdf));
        await sink.WriteAsync(CardTestData.Card(Design()), CancellationToken.None);
        await sink.CompleteAsync();
        Assert.Equal("old", File.ReadAllText(dir.File("cards.pdf")));
        Assert.Single(sink.WrittenFiles);
        Assert.NotEqual(dir.File("cards.pdf"), sink.WrittenFiles[0]);
    }

    [Theory]
    [InlineData("", CardImageFormat.Png, 300, 90, false)]
    [InlineData("x", CardImageFormat.Png, 50, 90, false)]
    [InlineData("x", CardImageFormat.Jpeg, 300, 0, false)]
    [InlineData("x", CardImageFormat.Jpeg, 300, 90, true)]
    [InlineData("x", CardImageFormat.Pdf, 300, 90, true)]
    public void Invalid_option_combinations_are_reported(string folder, CardImageFormat format, int dpi, int quality, bool transparent)
    {
        var options = new CardOutputOptions(folder, format, dpi, JpegQuality: quality, TransparentBackground: transparent);
        Assert.NotNull(options.Validate());
        Assert.Throws<ArgumentException>(() => new ExportCardSink(new FullFakeRenderer(), options, _ => null));
    }

    [Fact]
    public void Svg_needs_the_barcode_service()
    {
        using var dir = new TempDir();
        Assert.Throws<ArgumentException>(() => new ExportCardSink(new FullFakeRenderer(), new CardOutputOptions(dir.Path, CardImageFormat.Svg), _ => null));
    }

    [Fact]
    public void Sensible_defaults_are_valid() => Assert.Null(new CardOutputOptions("folder").Validate());
}
