using System.Net;
using System.Text.Json;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Configuration;
using Meridian.Core.Design;
using Meridian.Core.Models;
using Meridian.Core.Projects;
using Meridian.Core.Reconstruction;
using Xunit;

namespace Meridian.Tests;

/// <summary>Draws crisp synthetic test images (no anti-aliasing) so the geometry tests are deterministic.</summary>
internal sealed class TestCanvas
{
    public int Width { get; }
    public int Height { get; }
    private readonly byte[] _bgra;

    public TestCanvas(int width, int height, byte r = 255, byte g = 255, byte b = 255)
    {
        Width = width; Height = height;
        _bgra = new byte[width * height * 4];
        Fill(0, 0, width, height, r, g, b);
    }

    public void Pixel(int x, int y, byte r, byte g, byte b)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return;
        var i = (y * Width + x) * 4;
        _bgra[i] = b; _bgra[i + 1] = g; _bgra[i + 2] = r; _bgra[i + 3] = 255;
    }

    public void Fill(int x, int y, int w, int h, byte r, byte g, byte b)
    {
        for (var yy = y; yy < y + h; yy++)
            for (var xx = x; xx < x + w; xx++) Pixel(xx, yy, r, g, b);
    }

    public void Frame(int x, int y, int w, int h, int t, byte r, byte g, byte b)
    {
        Fill(x, y, w, t, r, g, b); Fill(x, y + h - t, w, t, r, g, b);
        Fill(x, y, t, h, r, g, b); Fill(x + w - t, y, t, h, r, g, b);
    }

    public void Disc(int x, int y, int w, int h, byte r, byte g, byte b)
    {
        double cx = x + w / 2.0, cy = y + h / 2.0, rx = w / 2.0, ry = h / 2.0;
        for (var yy = y; yy < y + h; yy++)
            for (var xx = x; xx < x + w; xx++)
            {
                var dx = (xx + 0.5 - cx) / rx; var dy = (yy + 0.5 - cy) / ry;
                if (dx * dx + dy * dy <= 1.0) Pixel(xx, yy, r, g, b);
            }
    }

    public void Paste(RawImage src, int x, int y)
    {
        for (var yy = 0; yy < src.Height; yy++)
            for (var xx = 0; xx < src.Width; xx++)
            {
                var i = (yy * src.Width + xx) * 4;
                Pixel(x + xx, y + yy, src.Bgra32[i + 2], src.Bgra32[i + 1], src.Bgra32[i]);
            }
    }

    public RawImage ToImage() => new(Width, Height, (byte[])_bgra.Clone());
}

internal sealed class FakeOcr : IOcrEngine
{
    public bool Available { get; init; } = true;
    public int Calls { get; private set; }
    public string Name => "fake";
    public EngineStatus GetStatus() => new(Available, Available ? "ready" : "fake OCR missing");
    public Task<IReadOnlyList<DetectedElement>> RecognizeAsync(RawImage image, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult<IReadOnlyList<DetectedElement>>(new[]
        {
            new DetectedElement { Kind = DetectedKind.Text, Text = "Hello", X = 10, Y = 10, Width = 80, Height = 20, Confidence = 0.9, Method = "ocr" }
        });
    }
}

internal sealed class RecordingHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();
    public int Calls { get; private set; }
    public List<HttpRequestMessage> Requests { get; } = new();
    public string? LastBody { get; private set; }

    public RecordingHandler Enqueue(Func<HttpRequestMessage, HttpResponseMessage> r) { _responses.Enqueue(r); return this; }
    public RecordingHandler Enqueue(HttpStatusCode code, string body) => Enqueue(_ => new HttpResponseMessage(code) { Content = new StringContent(body) });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        Requests.Add(request);
        LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        if (_responses.Count == 0) throw new HttpRequestException("no response queued");
        return _responses.Count > 1 ? _responses.Dequeue()(request) : _responses.Peek()(request);
    }
}

internal sealed class ThrowingHandler : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        throw new InvalidOperationException("The network must not be used here.");
    }
}

internal sealed class FakeConsent : IUploadConsent
{
    public bool Answer { get; init; }
    public int Asked { get; private set; }
    public UploadDisclosure? Last { get; private set; }
    public Task<bool> ConfirmUploadAsync(UploadDisclosure d, CancellationToken ct) { Asked++; Last = d; return Task.FromResult(Answer); }
}

internal sealed class FixedCloudCredentials : ICloudCredentials
{
    public string? Key { get; init; } = "sk-test-SECRET";
    public string? GetApiKey() => Key;
}

internal static class ReconstructionFixtures
{
    public static readonly ZXingBarcodeService Barcodes = new();

    public static CloudAiSettings Cloud => new() { Endpoint = "https://vision.example/v1/chat/completions", Model = "test-model", MaxRetries = 1, TimeoutSeconds = 30 };

    public static OpenAiCompatibleVisionClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler), (_, _) => Task.CompletedTask);

    public static string Reply(string content, int prompt = 100, int completion = 20) =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } }, usage = new { prompt_tokens = prompt, completion_tokens = completion } });

    public const string TextJson = "{\"texts\":[{\"text\":\"Anna Müller\",\"x\":0.1,\"y\":0.2,\"width\":0.4,\"height\":0.1,\"color\":\"#112233\",\"bold\":true,\"align\":\"center\",\"confidence\":0.9}]}";

    public static ImageAnalysisService Service(IOcrEngine ocr, ICloudTextProvider cloud, IUploadConsent consent, ICloudCredentials? keys = null) =>
        new(new GeometryAnalyzer(Barcodes), ocr, cloud, keys ?? new FixedCloudCredentials(), consent);

    /// <summary>500x400: filled red rectangle, blue circle, black line, green outlined rectangle.</summary>
    public static RawImage Shapes()
    {
        var c = new TestCanvas(500, 400);
        c.Fill(40, 40, 120, 70, 255, 0, 0);
        c.Disc(220, 40, 100, 100, 0, 0, 255);
        c.Fill(40, 180, 300, 3, 0, 0, 0);
        c.Frame(40, 230, 200, 120, 4, 0, 128, 0);
        return c.ToImage();
    }

    /// <summary>Ten dark blocks in a row, like the ink of a line of small text.</summary>
    public static RawImage TextLike()
    {
        var c = new TestCanvas(500, 400);
        for (var i = 0; i < 10; i++) c.Fill(100 + i * 14, 150, 6, 14, 30, 30, 30);
        return c.ToImage();
    }

    public static RawImage Photo()
    {
        var c = new TestCanvas(500, 400);
        for (var y = 0; y < 90; y++)
            for (var x = 0; x < 120; x++)
            {
                var cell = (x / 3) * 7919 + (y / 3) * 104729;
                var i = (int)((uint)(cell * 2654435761u) >> 8) % 40;
                c.Pixel(300 + x, 250 + y, (byte)((i * 37) % 200), (byte)((i * 91) % 200), (byte)((i * 53) % 200));
            }
        return c.ToImage();
    }
}

public class GeometryAnalyzerTests
{
    private static GeometryResult Analyze(RawImage image, CancellationToken ct = default) =>
        new GeometryAnalyzer(ReconstructionFixtures.Barcodes).Analyze(image, null, ct);

    [Fact]
    public void Solid_and_outlined_rectangles_circles_and_lines_are_found_with_exact_coordinates()
    {
        var result = Analyze(ReconstructionFixtures.Shapes());
        Assert.Equal("#FFFFFF", result.BackgroundHex);

        var filled = Assert.Single(result.Elements, e => e.Kind == DetectedKind.Rectangle && e.FillHex is not null);
        Assert.Equal((40, 40, 120, 70), (filled.X, filled.Y, filled.Width, filled.Height));
        Assert.Equal("#FF0000", filled.FillHex);

        var circle = Assert.Single(result.Elements, e => e.Kind == DetectedKind.Ellipse);
        Assert.InRange(circle.X, 219, 221);
        Assert.InRange(circle.Width, 98, 101);
        Assert.InRange(circle.Height, 98, 101);

        var line = Assert.Single(result.Elements, e => e.Kind == DetectedKind.Line);
        Assert.Equal((40, 180, 300, 3), (line.X, line.Y, line.Width, line.Height));

        var border = Assert.Single(result.Elements, e => e.Kind == DetectedKind.Rectangle && e.FillHex is null);
        Assert.Equal((40, 230, 200, 120), (border.X, border.Y, border.Width, border.Height));
        Assert.InRange(border.StrokeWidthPx, 3, 5);

        Assert.Equal(4, result.Elements.Count);   // nothing else was invented
    }

    [Fact]
    public void A_row_of_small_ink_blocks_is_reported_as_an_unread_text_region_not_as_text()
    {
        var result = Analyze(ReconstructionFixtures.TextLike());
        var region = Assert.Single(result.Elements);
        Assert.Equal(DetectedKind.TextRegion, region.Kind);
        Assert.True(region.NeedsReview);
        Assert.Null(region.Text);
        Assert.InRange(region.X, 99, 101);
        Assert.InRange(region.Width, 125, 135);
    }

    [Fact]
    public void A_many_coloured_area_is_a_separate_photo()
    {
        var result = Analyze(ReconstructionFixtures.Photo());
        var photo = Assert.Single(result.Elements);
        Assert.Equal(DetectedKind.Photo, photo.Kind);
        Assert.InRange(photo.X, 298, 302);
        Assert.InRange(photo.Width, 118, 124);
    }

    [Fact]
    public void A_blank_image_gives_a_warning_and_no_objects()
    {
        var result = Analyze(new TestCanvas(200, 100).ToImage());
        Assert.Empty(result.Elements);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void A_coloured_background_is_detected_and_not_turned_into_an_object()
    {
        var c = new TestCanvas(300, 200, 20, 60, 140);
        c.Fill(50, 50, 80, 40, 250, 250, 250);
        var result = Analyze(c.ToImage());
        Assert.Equal("#143C8C", result.BackgroundHex);
        var rect = Assert.Single(result.Elements);
        Assert.Equal(DetectedKind.Rectangle, rect.Kind);
    }

    [Fact]
    public void Tiny_and_absurd_images_are_rejected_with_a_clear_error()
    {
        Assert.Throws<ReconstructionException>(() => Analyze(new RawImage(4, 4, new byte[64])));
        Assert.Throws<ReconstructionException>(() => Analyze(new RawImage(10, 10, new byte[10])));
    }

    [Fact]
    public void Cancellation_stops_the_analysis()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => Analyze(ReconstructionFixtures.Shapes(), cts.Token));
    }

    [Fact]
    public void Large_images_are_analysed_at_reduced_size_but_reported_in_original_pixels()
    {
        var c = new TestCanvas(3200, 2000);
        c.Fill(800, 400, 1600, 800, 255, 0, 0);
        var rect = Assert.Single(Analyze(c.ToImage()).Elements);
        Assert.Equal(DetectedKind.Rectangle, rect.Kind);
        Assert.InRange(rect.X, 796, 804);
        Assert.InRange(rect.Width, 1590, 1610);
    }
}

public class CodeDetectionTests
{
    private static RawImage OnCanvas(RawImage code, int w, int h, int x, int y)
    {
        var c = new TestCanvas(w, h);
        c.Paste(code, x, y);
        return c.ToImage();
    }

    private static GeometryResult Analyze(RawImage image) => new GeometryAnalyzer(ReconstructionFixtures.Barcodes).Analyze(image);

    [Fact]
    public void A_qr_code_is_decoded_from_the_image()
    {
        var qr = ReconstructionFixtures.Barcodes.Generate(new BarcodeRequest("MERIDIAN-QR-001", BarcodeSymbology.Qr, 220, 220));
        var result = Analyze(OnCanvas(qr, 400, 400, 90, 90));
        var code = Assert.Single(result.Elements);
        Assert.Equal(DetectedKind.Code, code.Kind);
        Assert.Equal("MERIDIAN-QR-001", code.CodeData);
        Assert.Equal("QR_CODE", code.CodeFormat);
        Assert.True(code.X <= 200 && code.X + code.Width >= 200 && code.Y <= 200 && code.Y + code.Height >= 200);
    }

    [Fact]
    public void A_code128_barcode_is_decoded_and_its_bars_are_not_reported_as_lines()
    {
        var bar = ReconstructionFixtures.Barcodes.Generate(new BarcodeRequest("ABC-12345", BarcodeSymbology.Code128, 400, 120));
        var result = Analyze(OnCanvas(bar, 500, 300, 50, 90));
        Assert.DoesNotContain(result.Elements, e => e.Kind == DetectedKind.Line);
        var code = Assert.Single(result.Elements, e => e.Kind == DetectedKind.Code);
        Assert.Equal("ABC-12345", code.CodeData);
        Assert.Equal("CODE_128", code.CodeFormat);
    }

    [Theory]
    [InlineData("5901234123457", BarcodeSymbology.Ean13, "EAN_13")]
    [InlineData("ABC123", BarcodeSymbology.Code39, "CODE_39")]
    public void Other_linear_codes_are_decoded(string data, BarcodeSymbology symbology, string format)
    {
        var bar = ReconstructionFixtures.Barcodes.Generate(new BarcodeRequest(data, symbology, 420, 130));
        var code = Assert.Single(Analyze(OnCanvas(bar, 520, 300, 50, 80)).Elements, e => e.Kind == DetectedKind.Code);
        Assert.Equal(data, code.CodeData);
        Assert.Equal(format, code.CodeFormat);
    }

    [Fact]
    public void A_code_that_cannot_be_decoded_is_kept_as_an_image_flagged_for_review_and_no_data_is_invented()
    {
        var c = new TestCanvas(400, 400);
        // A checkerboard has the stripes and bi-level look of a code but no valid finder pattern, so it cannot decode.
        for (var by = 0; by < 20; by++)
            for (var bx = 0; bx < 20; bx++)
                if ((bx + by) % 2 == 0) c.Fill(100 + bx * 8, 100 + by * 8, 8, 8, 0, 0, 0);
        var result = Analyze(c.ToImage());
        Assert.DoesNotContain(result.Elements, e => e.Kind == DetectedKind.Code);
        var flagged = Assert.Single(result.Elements);
        Assert.Equal(DetectedKind.Graphic, flagged.Kind);
        Assert.True(flagged.NeedsReview);
        Assert.Contains("could not be decoded", flagged.Note);
        Assert.Null(flagged.CodeData);
    }
}

public class DesignReconstructorTests
{
    private static ReconstructionOutcome Build(RawImage image, TempDir dir, ProcessingMode mode = ProcessingMode.Offline, double dpi = 300)
    {
        var geo = new GeometryAnalyzer(ReconstructionFixtures.Barcodes).Analyze(image);
        var analysis = new AnalysisResult(image.Width, image.Height, geo.BackgroundHex, geo.Elements, geo.Warnings, "test");
        return new DesignReconstructor(ReconstructionFixtures.Barcodes).Build(analysis, image, new ReconstructionOptions(dir.File("assets"), dpi));
    }

    [Fact]
    public void Shapes_become_native_shape_objects_with_correct_millimetre_dimensions_and_layer_order()
    {
        using var dir = new TempDir();
        var outcome = Build(ReconstructionFixtures.Shapes(), dir);
        var design = outcome.Design;
        Assert.Equal(500 / 300.0 * 25.4, design.Size.WidthMm, 1);
        Assert.Equal(400 / 300.0 * 25.4, design.Size.HeightMm, 1);

        var shapes = design.Front.Elements.OfType<ShapeElement>().ToList();
        Assert.Equal(4, shapes.Count);
        Assert.Empty(design.Front.Elements.OfType<ImageElement>());

        var filled = Assert.Single(shapes, s => s.Shape == ShapeKind.Rectangle && s.FillColorHex == "#FF0000");
        Assert.Equal(120 / 300.0 * 25.4, filled.Width, 2);
        Assert.Equal(70 / 300.0 * 25.4, filled.Height, 2);
        Assert.Equal(40 / 300.0 * 25.4, filled.X, 2);

        var border = Assert.Single(shapes, s => s.FillColorHex is null && s.Shape == ShapeKind.Rectangle);
        Assert.True(border.StrokeWidthMm > 0);

        var order = design.Front.Elements.ToList();
        Assert.True(order.IndexOf(filled) < order.IndexOf(border));                      // filled shapes sit behind outlines
        Assert.True(order.IndexOf(border) < order.IndexOf(shapes.Single(s => s.Shape == ShapeKind.Line)));

        Assert.All(design.Front.Elements, e => Assert.NotNull(e.Source));
        Assert.Equal(4, outcome.Report.ShapeObjects);
        Assert.False(outcome.Report.IsFlattened);
    }

    [Fact]
    public void Unread_text_stays_a_separate_image_and_the_result_is_never_called_editable()
    {
        using var dir = new TempDir();
        var outcome = Build(ReconstructionFixtures.TextLike(), dir);
        var image = Assert.IsType<ImageElement>(Assert.Single(outcome.Design.Front.Elements));
        Assert.True(File.Exists(image.AssetPath));
        Assert.True(image.Source!.NeedsReview);
        Assert.Equal(0, outcome.Report.TextObjects);
        Assert.True(outcome.Report.IsFlattened);
        Assert.StartsWith("Not editable", outcome.Report.Summary);
        Assert.NotEmpty(outcome.Report.ManualCorrections);
        Assert.Equal(1, outcome.Report.UncertainElements);
    }

    [Fact]
    public void A_decoded_qr_code_becomes_a_native_code_object_that_decodes_to_the_same_data()
    {
        using var dir = new TempDir();
        var qr = ReconstructionFixtures.Barcodes.Generate(new BarcodeRequest("https://example.org/e/42", BarcodeSymbology.Qr, 220, 220));
        var canvas = new TestCanvas(400, 400);
        canvas.Paste(qr, 90, 90);
        var outcome = Build(canvas.ToImage(), dir);
        var code = Assert.IsType<BarcodeElement>(Assert.Single(outcome.Design.Front.Elements));
        Assert.Equal(BarcodeSymbology.Qr, code.Symbology);
        Assert.Equal("https://example.org/e/42", code.Content);
        var again = ReconstructionFixtures.Barcodes.Decode(ReconstructionFixtures.Barcodes.Generate(new BarcodeRequest(code.Content, code.Symbology, 300, 300)));
        Assert.Equal(code.Content, again!.Text);
        Assert.Equal(1, outcome.Report.CodeObjects);
    }

    [Fact]
    public void Recognised_text_becomes_an_editable_text_object_with_its_source_recorded()
    {
        using var dir = new TempDir();
        var image = new TestCanvas(600, 400).ToImage();
        var analysis = new AnalysisResult(600, 400, "#FFFFFF", new[]
        {
            new DetectedElement { Kind = DetectedKind.Text, Text = "Anna Müller\nEngineer", X = 60, Y = 80, Width = 300, Height = 90, ColorHex = "#112233", Bold = true,
                                  Alignment = "center", Confidence = 0.9, Method = "cloud-text" }
        }, Array.Empty<string>(), "test");
        var outcome = new DesignReconstructor(ReconstructionFixtures.Barcodes).Build(analysis, image, new ReconstructionOptions(dir.File("a")));
        var text = Assert.IsType<TextElement>(Assert.Single(outcome.Design.Front.Elements));
        Assert.Equal("Anna Müller\nEngineer", text.Text);
        Assert.True(text.Bold);
        Assert.Equal(HorizontalAlign.Center, text.HorizontalAlign);
        Assert.Equal("#112233", text.ColorHex);
        Assert.True(text.Multiline);
        Assert.InRange(text.FontSizePt, 4, 200);
        Assert.Equal(60, text.Source!.SourceX);
        Assert.Equal("cloud-text", text.Source.Method);
        Assert.Equal(1, outcome.Report.TextObjects);
    }

    [Fact]
    public void The_reconstructed_project_saves_and_reopens_with_all_objects_and_provenance()
    {
        using var dir = new TempDir();
        var outcome = Build(ReconstructionFixtures.Shapes(), dir);
        var path = dir.File("rebuilt.meridian");
        ProjectFile.Save(new MeridianProject { Name = "rebuilt", Design = outcome.Design }, path);
        var loaded = ProjectFile.Load(path, dir.File("extract")).Project.Design;
        Assert.Equal(outcome.Design.Front.Elements.Count, loaded.Front.Elements.Count);
        Assert.Equal(outcome.Design.Size, loaded.Size);
        var first = loaded.Front.Elements[0];
        Assert.NotNull(first.Source);
        Assert.Equal("colour-segmentation", first.Source!.Method);
        Assert.Equal(outcome.Design.Front.BackgroundColorHex, loaded.Front.BackgroundColorHex);
    }

    [Fact]
    public void Images_are_saved_inside_the_project_and_reopen_as_separate_objects()
    {
        using var dir = new TempDir();
        var outcome = Build(ReconstructionFixtures.Photo(), dir);
        var path = dir.File("photo.meridian");
        ProjectFile.Save(new MeridianProject { Name = "photo", Design = outcome.Design }, path);
        var loaded = ProjectFile.Load(path, dir.File("extract")).Project.Design;
        var image = Assert.IsType<ImageElement>(Assert.Single(loaded.Front.Elements));
        Assert.True(File.Exists(image.AssetPath));
    }

    [Fact]
    public void Card_size_follows_dpi_and_is_clamped_to_what_Meridian_supports()
    {
        using var dir = new TempDir();
        var big = Build(new TestCanvas(2000, 1200).ToImage(), dir, dpi: 72);   // 706 mm wide at 72 dpi
        Assert.True(big.Design.Size.WidthMm <= CardSize.MaxMm);
        Assert.Contains(big.Report.Warnings, w => w.Contains("scaled down"));
        var tiny = Build(new TestCanvas(60, 40).ToImage(), dir, dpi: 300);
        Assert.True(tiny.Design.Size.IsValid);
        Assert.Contains(tiny.Report.Warnings, w => w.Contains("scaled up"));
    }

    [Fact]
    public void An_empty_analysis_creates_an_empty_design_and_says_so()
    {
        using var dir = new TempDir();
        var outcome = Build(new TestCanvas(300, 200).ToImage(), dir);
        Assert.Empty(outcome.Design.Front.Elements);
        Assert.Equal(0, outcome.Report.DetectedElements);
        Assert.Contains("No elements", outcome.Report.Summary);
    }
}

public class CloudParsingTests
{
    [Fact]
    public void Normalised_text_boxes_are_converted_to_pixels_and_unicode_is_preserved()
    {
        var json = "{\"texts\":[{\"text\":\"Привет 你好\",\"x\":0.1,\"y\":0.2,\"width\":0.5,\"height\":0.1,\"confidence\":0.9,\"color\":\"#ff0000\"}]}";
        var t = Assert.Single(CloudResponseParser.ParseTexts(json, 1000, 500, 800, 400));
        Assert.Equal("Привет 你好", t.Text);
        Assert.Equal((100, 100, 500, 50), (t.X, t.Y, t.Width, t.Height));
        Assert.Equal("#FF0000", t.ColorHex);
        Assert.Equal("cloud-text", t.Method);
    }

    [Fact]
    public void Answers_wrapped_in_code_fences_still_parse_and_pixel_boxes_use_the_uploaded_size()
    {
        var content = "Here you go:\n```json\n{\"texts\":[{\"text\":\"A {b}\",\"x\":80,\"y\":40,\"width\":160,\"height\":40}]}\n```";
        var t = Assert.Single(CloudResponseParser.ParseTexts(content, 1000, 500, 800, 400));
        Assert.Equal("A {b}", t.Text);
        Assert.Equal((100, 50, 200, 50), (t.X, t.Y, t.Width, t.Height));
    }

    [Fact]
    public void Boxes_outside_the_image_are_clamped_and_unusable_entries_are_dropped_not_invented()
    {
        var json = "{\"texts\":[{\"text\":\"edge\",\"x\":0.9,\"y\":0.9,\"width\":0.5,\"height\":0.5},{\"text\":\"\",\"x\":0,\"y\":0,\"width\":1,\"height\":1},{\"text\":\"nobox\"}]}";
        var t = Assert.Single(CloudResponseParser.ParseTexts(json, 100, 100, 100, 100));
        Assert.Equal(90, t.X);
        Assert.Equal(10, t.Width);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"other\":[]}")]
    [InlineData("{\"texts\": [ {")]
    public void Malformed_answers_raise_a_provider_error(string content) =>
        Assert.Throws<CloudProviderException>(() => CloudResponseParser.ParseTexts(content, 100, 100, 100, 100));

    [Fact]
    public void Low_model_confidence_marks_the_text_for_review_and_is_never_reported_as_certain()
    {
        var json = "{\"texts\":[{\"text\":\"x\",\"x\":0,\"y\":0,\"width\":0.5,\"height\":0.5,\"confidence\":0.3},{\"text\":\"y\",\"x\":0,\"y\":0.5,\"width\":0.5,\"height\":0.5,\"confidence\":1.0}]}";
        var items = CloudResponseParser.ParseTexts(json, 100, 100, 100, 100);
        Assert.True(items[0].NeedsReview);
        Assert.True(items[1].Confidence < 1.0);
    }
}

public class ElementMergerTests
{
    [Fact]
    public void Recognised_text_replaces_the_matching_unread_region_and_uses_its_tight_bounds()
    {
        var region = new DetectedElement { Kind = DetectedKind.TextRegion, X = 100, Y = 100, Width = 200, Height = 30, ColorHex = "#101010", NeedsReview = true };
        var photo = new DetectedElement { Kind = DetectedKind.Photo, X = 0, Y = 0, Width = 50, Height = 50 };
        var text = new DetectedElement { Kind = DetectedKind.Text, Text = "Hi", X = 105, Y = 98, Width = 190, Height = 34, Method = "cloud-text" };
        var merged = ElementMerger.MergeText(new[] { region, photo }, new[] { text });
        Assert.DoesNotContain(merged, e => e.Kind == DetectedKind.TextRegion);
        Assert.Contains(merged, e => e.Kind == DetectedKind.Photo);
        var t = Assert.Single(merged, e => e.Kind == DetectedKind.Text);
        Assert.Equal((100, 100, 200, 30), (t.X, t.Y, t.Width, t.Height));
        Assert.Equal("#101010", t.ColorHex);
    }

    [Fact]
    public void Text_with_no_matching_region_is_still_added_and_unmatched_regions_are_kept()
    {
        var region = new DetectedElement { Kind = DetectedKind.TextRegion, X = 0, Y = 0, Width = 20, Height = 10 };
        var text = new DetectedElement { Kind = DetectedKind.Text, Text = "far", X = 300, Y = 300, Width = 50, Height = 20 };
        var merged = ElementMerger.MergeText(new[] { region }, new[] { text });
        Assert.Equal(2, merged.Count);
    }
}

public class CloudClientTests
{
    private static readonly RawImage Image = ReconstructionFixtures.Shapes();

    [Fact]
    public async Task A_successful_call_returns_text_usage_and_sends_the_key_only_as_a_bearer_header()
    {
        var handler = new RecordingHandler().Enqueue(HttpStatusCode.OK, ReconstructionFixtures.Reply(ReconstructionFixtures.TextJson));
        var result = await ReconstructionFixtures.Client(handler).ExtractTextAsync(Image, ReconstructionFixtures.Cloud, "sk-test-SECRET", null, CancellationToken.None);
        var text = Assert.Single(result.Elements);
        Assert.Equal("Anna Müller", text.Text);
        Assert.Equal(100, result.Usage.PromptTokens);
        Assert.Equal(1, result.Usage.Requests);
        Assert.Equal("Bearer", handler.Requests[0].Headers.Authorization!.Scheme);
        Assert.DoesNotContain("sk-test-SECRET", handler.LastBody);
        Assert.Contains("data:image/png;base64,", handler.LastBody);
        Assert.Contains("test-model", handler.LastBody);
    }

    [Fact]
    public async Task No_authorization_header_is_sent_when_there_is_no_key_for_example_a_local_server()
    {
        var handler = new RecordingHandler().Enqueue(HttpStatusCode.OK, ReconstructionFixtures.Reply(ReconstructionFixtures.TextJson));
        var settings = ReconstructionFixtures.Cloud with { Endpoint = "http://localhost:11434/v1/chat/completions" };
        await ReconstructionFixtures.Client(handler).ExtractTextAsync(Image, settings, null, null, CancellationToken.None);
        Assert.Null(handler.Requests[0].Headers.Authorization);
    }

    [Fact]
    public async Task A_rejected_key_fails_immediately_without_retrying_and_without_echoing_the_key()
    {
        var handler = new RecordingHandler().Enqueue(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"bad key sk-test-SECRET\"}}");
        var ex = await Assert.ThrowsAsync<CloudProviderException>(() =>
            ReconstructionFixtures.Client(handler).ExtractTextAsync(Image, ReconstructionFixtures.Cloud, "sk-test-SECRET", null, CancellationToken.None));
        Assert.Equal(401, ex.StatusCode);
        Assert.Equal(1, handler.Calls);
        Assert.DoesNotContain("sk-test-SECRET", ex.Message);
    }

    [Fact]
    public async Task Server_errors_are_retried_and_a_later_success_is_used()
    {
        var handler = new RecordingHandler()
            .Enqueue(HttpStatusCode.ServiceUnavailable, "busy")
            .Enqueue(HttpStatusCode.OK, ReconstructionFixtures.Reply(ReconstructionFixtures.TextJson));
        var result = await ReconstructionFixtures.Client(handler).ExtractTextAsync(Image, ReconstructionFixtures.Cloud, "k", null, CancellationToken.None);
        Assert.Equal(2, handler.Calls);
        Assert.Equal(2, result.Usage.Requests);
    }

    [Fact]
    public async Task Retries_stop_at_the_configured_limit()
    {
        var handler = new RecordingHandler().Enqueue(HttpStatusCode.TooManyRequests, "slow down");
        var settings = ReconstructionFixtures.Cloud with { MaxRetries = 2 };
        await Assert.ThrowsAsync<CloudProviderException>(() => ReconstructionFixtures.Client(handler).ExtractTextAsync(Image, settings, "k", null, CancellationToken.None));
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task A_network_failure_becomes_a_provider_error()
    {
        var handler = new RecordingHandler();   // nothing queued -> HttpRequestException
        var settings = ReconstructionFixtures.Cloud with { MaxRetries = 0 };
        var ex = await Assert.ThrowsAsync<CloudProviderException>(() => ReconstructionFixtures.Client(handler).ExtractTextAsync(Image, settings, "k", null, CancellationToken.None));
        Assert.Contains("could not be reached", ex.Message);
    }

    [Fact]
    public async Task Cancellation_is_honoured_and_is_not_reported_as_a_provider_failure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handler = new RecordingHandler().Enqueue(HttpStatusCode.OK, ReconstructionFixtures.Reply(ReconstructionFixtures.TextJson));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReconstructionFixtures.Client(handler).ExtractTextAsync(Image, ReconstructionFixtures.Cloud, "k", null, cts.Token));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Invalid_settings_are_refused_before_any_request()
    {
        var handler = new RecordingHandler();
        await Assert.ThrowsAsync<CloudProviderException>(() =>
            ReconstructionFixtures.Client(handler).ExtractTextAsync(Image, new CloudAiSettings(), null, null, CancellationToken.None));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public void The_upload_is_reduced_to_the_configured_side_length_and_size()
    {
        var big = new TestCanvas(3000, 2000).ToImage();
        var (sent, png) = OpenAiCompatibleVisionClient.PrepareUpload(big, ReconstructionFixtures.Cloud with { MaxImageSidePx = 1000 });
        Assert.True(Math.Max(sent.Width, sent.Height) <= 1000);
        Assert.True(png.Length <= 4096 * 1024);
        Assert.Equal(big.Width, 3000);   // the original is untouched
    }

    [Theory]
    [InlineData("", "m", "endpoint")]
    [InlineData("ftp://x", "m", "http")]
    [InlineData("http://example.com/v1", "m", "localhost")]
    [InlineData("https://example.com/v1", "", "model")]
    public void Settings_validation_explains_what_to_fix(string endpoint, string model, string expected)
    {
        var problem = new CloudAiSettings { Endpoint = endpoint, Model = model }.Validate();
        Assert.NotNull(problem);
        Assert.Contains(expected, problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Valid_settings_pass_and_local_http_is_allowed()
    {
        Assert.Null(ReconstructionFixtures.Cloud.Validate());
        Assert.Null((ReconstructionFixtures.Cloud with { Endpoint = "http://127.0.0.1:8080/v1/chat/completions" }).Validate());
        Assert.NotNull((ReconstructionFixtures.Cloud with { TimeoutSeconds = 1 }).Validate());
    }
}

public class ImageAnalysisServiceTests
{
    private static readonly RawImage Image = ReconstructionFixtures.TextLike();

    [Fact]
    public async Task Offline_mode_never_touches_the_network_even_when_cloud_is_configured()
    {
        var net = new ThrowingHandler();
        var consent = new FakeConsent { Answer = true };
        var service = ReconstructionFixtures.Service(new UnavailableOcrEngine(), ReconstructionFixtures.Client(net), consent);
        var result = await service.AnalyzeAsync(Image, new AnalysisRequest(ProcessingMode.Offline, ReconstructionFixtures.Cloud));
        Assert.Equal(0, net.Calls);
        Assert.Equal(0, consent.Asked);
        Assert.StartsWith("Offline", result.ModeUsed);
        Assert.Contains(result.Warnings, w => w.Contains("not installed"));
        Assert.Contains(result.Elements, e => e.Kind == DetectedKind.TextRegion);
    }

    [Fact]
    public async Task Cloud_mode_asks_for_consent_first_and_shows_what_will_be_sent()
    {
        var handler = new RecordingHandler().Enqueue(HttpStatusCode.OK, ReconstructionFixtures.Reply(ReconstructionFixtures.TextJson));
        var consent = new FakeConsent { Answer = true };
        var service = ReconstructionFixtures.Service(new UnavailableOcrEngine(), ReconstructionFixtures.Client(handler), consent);
        var result = await service.AnalyzeAsync(Image, new AnalysisRequest(ProcessingMode.Cloud, ReconstructionFixtures.Cloud));
        Assert.Equal(1, consent.Asked);
        Assert.Equal("vision.example", consent.Last!.EndpointHost);
        Assert.Equal("test-model", consent.Last.Model);
        Assert.True(consent.Last.ApproximateBytes > 0);
        Assert.Equal(1, handler.Calls);
        Assert.StartsWith("Cloud AI (vision.example", result.ModeUsed);
        Assert.Contains(result.Elements, e => e.Kind == DetectedKind.Text && e.Text == "Anna Müller");
    }

    [Fact]
    public async Task Declining_the_upload_sends_nothing_and_says_so()
    {
        var net = new ThrowingHandler();
        var consent = new FakeConsent { Answer = false };
        var service = ReconstructionFixtures.Service(new UnavailableOcrEngine(), ReconstructionFixtures.Client(net), consent);
        var result = await service.AnalyzeAsync(Image, new AnalysisRequest(ProcessingMode.Cloud, ReconstructionFixtures.Cloud));
        Assert.Equal(0, net.Calls);
        Assert.Contains(result.Warnings, w => w.Contains("declined"));
        Assert.Contains("nothing uploaded", result.ModeUsed);
    }

    [Fact]
    public async Task Cloud_mode_without_a_configured_provider_is_a_clear_error_not_a_silent_fallback()
    {
        var service = ReconstructionFixtures.Service(new UnavailableOcrEngine(), ReconstructionFixtures.Client(new ThrowingHandler()), new FakeConsent { Answer = true });
        var ex = await Assert.ThrowsAsync<ReconstructionException>(() => service.AnalyzeAsync(Image, new AnalysisRequest(ProcessingMode.Cloud, new CloudAiSettings())));
        Assert.Contains("not configured", ex.Message);
    }

    [Fact]
    public async Task Automatic_mode_prefers_local_text_recognition_and_uploads_nothing()
    {
        var net = new ThrowingHandler();
        var consent = new FakeConsent { Answer = true };
        var ocr = new FakeOcr();
        var service = ReconstructionFixtures.Service(ocr, ReconstructionFixtures.Client(net), consent);
        var result = await service.AnalyzeAsync(Image, new AnalysisRequest(ProcessingMode.Automatic, ReconstructionFixtures.Cloud));
        Assert.Equal(1, ocr.Calls);
        Assert.Equal(0, net.Calls);
        Assert.Equal(0, consent.Asked);
        Assert.Equal("Offline AI (on this PC)", result.ModeUsed);
        Assert.Contains(result.Elements, e => e.Kind == DetectedKind.Text && e.Text == "Hello");
    }

    [Fact]
    public async Task Automatic_mode_without_cloud_configuration_stays_offline_and_explains_it()
    {
        var net = new ThrowingHandler();
        var service = ReconstructionFixtures.Service(new UnavailableOcrEngine(), ReconstructionFixtures.Client(net), new FakeConsent { Answer = true });
        var result = await service.AnalyzeAsync(Image, new AnalysisRequest(ProcessingMode.Automatic, new CloudAiSettings()));
        Assert.Equal(0, net.Calls);
        Assert.Contains(result.Warnings, w => w.Contains("not configured"));
        Assert.StartsWith("Automatic", result.ModeUsed);
    }

    [Fact]
    public async Task Automatic_mode_with_a_configured_provider_still_asks_before_uploading()
    {
        var net = new ThrowingHandler();
        var consent = new FakeConsent { Answer = false };
        var service = ReconstructionFixtures.Service(new UnavailableOcrEngine(), ReconstructionFixtures.Client(net), consent);
        var result = await service.AnalyzeAsync(Image, new AnalysisRequest(ProcessingMode.Automatic, ReconstructionFixtures.Cloud));
        Assert.Equal(1, consent.Asked);
        Assert.Equal(0, net.Calls);
        Assert.Contains("nothing uploaded", result.ModeUsed);
    }

    [Fact]
    public async Task A_failing_provider_does_not_crash_the_analysis_and_the_failure_is_reported()
    {
        var handler = new RecordingHandler().Enqueue(HttpStatusCode.InternalServerError, "boom");
        var settings = ReconstructionFixtures.Cloud with { MaxRetries = 0 };
        var service = ReconstructionFixtures.Service(new UnavailableOcrEngine(), ReconstructionFixtures.Client(handler), new FakeConsent { Answer = true });
        var result = await service.AnalyzeAsync(Image, new AnalysisRequest(ProcessingMode.Cloud, settings));
        Assert.Contains(result.Warnings, w => w.Contains("cloud provider failed"));
        Assert.Contains(result.Elements, e => e.Kind == DetectedKind.TextRegion);   // local results are kept
    }

    [Fact]
    public async Task A_failing_ocr_engine_is_reported_and_local_results_are_kept()
    {
        var service = ReconstructionFixtures.Service(new ThrowingOcr(), ReconstructionFixtures.Client(new ThrowingHandler()), new FakeConsent());
        var result = await service.AnalyzeAsync(Image, new AnalysisRequest(ProcessingMode.Offline, new CloudAiSettings()));
        Assert.Contains(result.Warnings, w => w.Contains("recognition failed"));
        Assert.NotEmpty(result.Elements);
    }

    [Fact]
    public async Task Cancellation_before_or_during_analysis_is_propagated()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var service = ReconstructionFixtures.Service(new UnavailableOcrEngine(), ReconstructionFixtures.Client(new ThrowingHandler()), new FakeConsent());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.AnalyzeAsync(Image, new AnalysisRequest(ProcessingMode.Offline, new CloudAiSettings()), null, cts.Token));
    }

    private sealed class ThrowingOcr : IOcrEngine
    {
        public string Name => "throwing";
        public EngineStatus GetStatus() => new(true, "ready");
        public Task<IReadOnlyList<DetectedElement>> RecognizeAsync(RawImage image, CancellationToken ct) => throw new InvalidOperationException("model crashed");
    }
}

public class CloudCredentialStoreTests
{
    private sealed class ReversingProtector : ISecretProtector
    {
        public string Protect(string plainText) => new(plainText.Reverse().ToArray());
        public string? Unprotect(string protectedValue) => new(protectedValue.Reverse().ToArray());
    }

    [Fact]
    public void The_key_is_stored_protected_read_back_and_can_be_cleared()
    {
        using var dir = new TempDir();
        var store = new CloudCredentialStore(dir.File("cred.dat"), new ReversingProtector());
        Assert.False(store.HasKey);
        store.Save("  sk-abc123  ");
        Assert.DoesNotContain("sk-abc123", File.ReadAllText(dir.File("cred.dat")));
        Assert.Equal("sk-abc123", store.GetApiKey());
        Assert.True(store.HasKey);
        store.Clear();
        Assert.Null(store.GetApiKey());
        Assert.False(File.Exists(dir.File("cred.dat")));
        store.Clear();   // clearing twice is harmless
    }

    [Fact]
    public void Empty_keys_are_refused()
    {
        using var dir = new TempDir();
        Assert.Throws<ArgumentException>(() => new CloudCredentialStore(dir.File("c.dat"), new IdentityProtector()).Save("   "));
    }

    [Fact]
    public void The_key_never_appears_in_settings_files()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonSettingsService>.Instance;
        new CloudCredentialStore(Path.Combine(dir.Path, "c.dat"), new IdentityProtector()).Save("sk-never-in-settings");
        new JsonSettingsService(paths, log).Save(new AppSettings { AiMode = ProcessingMode.Cloud, CloudAi = ReconstructionFixtures.Cloud });
        Assert.DoesNotContain("sk-never-in-settings", File.ReadAllText(paths.SettingsFile));
    }
}

public class ReconstructionCompatibilityTests
{
    [Fact]
    public void Older_settings_files_load_with_offline_mode_and_empty_cloud_settings()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        File.WriteAllText(paths.SettingsFile, "{ \"Theme\": \"Dark\", \"ExportDpi\": 600 }");
        var s = new JsonSettingsService(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonSettingsService>.Instance).Current;
        Assert.Equal(ProcessingMode.Offline, s.AiMode);
        Assert.False(s.CloudAi.IsConfigured);
        Assert.Equal(600, s.ExportDpi);
    }

    [Fact]
    public void Cloud_settings_and_mode_survive_a_restart()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonSettingsService>.Instance;
        var first = new JsonSettingsService(paths, log);
        first.Save(first.Current with { AiMode = ProcessingMode.Automatic, CloudAi = ReconstructionFixtures.Cloud with { MaxImageSidePx = 1200 } });
        var second = new JsonSettingsService(paths, log).Current;
        Assert.Equal(ProcessingMode.Automatic, second.AiMode);
        Assert.Equal(1200, second.CloudAi.MaxImageSidePx);
        Assert.Equal("test-model", second.CloudAi.Model);
    }

    [Fact]
    public void Hand_made_objects_write_no_source_entry_and_old_project_json_loads_without_one()
    {
        var design = CardTestData.Design(new ShapeElement { Width = 10, Height = 10 });
        var json = ProjectSerializer.ToJson(new MeridianProject { Name = "x", Design = design });
        Assert.DoesNotContain("\"source\"", json);
        var back = ProjectSerializer.FromJson(json);
        Assert.Null(back.Design.Front.Elements[0].Source);
    }

    [Fact]
    public void Source_information_survives_serialisation()
    {
        var info = new ReconstructionInfo { Method = "ocr", Confidence = 0.8, SourceX = 1, SourceY = 2, SourceWidth = 3, SourceHeight = 4, NeedsReview = true, Note = "n" };
        var design = CardTestData.Design(new TextElement { Text = "a", Source = info });
        var back = ProjectSerializer.FromJson(ProjectSerializer.ToJson(new MeridianProject { Name = "x", Design = design }));
        Assert.Equal(info, back.Design.Front.Elements[0].Source);
    }
}

public class ImageOpsTests
{
    [Fact]
    public void Rotating_by_90_swaps_the_size_and_moves_pixels_clockwise()
    {
        var c = new TestCanvas(4, 2);
        c.Pixel(0, 0, 255, 0, 0);   // top-left
        var rotated = ImageOps.Rotate(c.ToImage(), 90);
        Assert.Equal((2, 4), (rotated.Width, rotated.Height));
        // Top-left moves to top-right after a clockwise quarter turn.
        var i = (0 * rotated.Width + 1) * 4;
        Assert.Equal(255, rotated.Bgra32[i + 2]);
        Assert.Equal(0, rotated.Bgra32[i + 1]);
        Assert.Equal(4, ImageOps.Rotate(rotated, 270).Width);
        Assert.Throws<ArgumentException>(() => ImageOps.Rotate(rotated, 45));
    }

    [Fact]
    public void Crop_is_clamped_to_the_image_and_does_not_modify_the_source()
    {
        var c = new TestCanvas(10, 10);
        var src = c.ToImage();
        var crop = ImageOps.Crop(src, 8, 8, 50, 50);
        Assert.Equal((2, 2), (crop.Width, crop.Height));
        Assert.Equal(10, src.Width);
    }

    [Fact]
    public void Downscale_averages_blocks()
    {
        var c = new TestCanvas(4, 4);
        c.Fill(0, 0, 2, 2, 0, 0, 0);
        var small = ImageOps.Downscale(c.ToImage(), 2, out var scale);
        Assert.Equal(2, scale);
        Assert.Equal((2, 2), (small.Width, small.Height));
        Assert.Equal(0, small.Bgra32[0]);
        Assert.Equal(255, small.Bgra32[4]);
    }

    [Fact]
    public void Oversized_images_are_refused_with_the_limit_in_the_message()
    {
        var ex = Assert.Throws<ReconstructionException>(() => ImageOps.Validate(new RawImage(9000, 9000, Array.Empty<byte>())));
        Assert.Contains("megapixels", ex.Message);
    }

    [Fact]
    public void Pixel_similarity_is_a_measured_statistic()
    {
        var white = new TestCanvas(50, 50).ToImage();
        var black = new TestCanvas(50, 50, 0, 0, 0).ToImage();
        Assert.Equal(1.0, ImageSimilarity.PixelSimilarity(white, white), 6);
        Assert.Equal(0.0, ImageSimilarity.PixelSimilarity(white, black), 6);
        var half = new TestCanvas(50, 50);
        half.Fill(0, 0, 25, 50, 0, 0, 0);
        Assert.InRange(ImageSimilarity.PixelSimilarity(white, half.ToImage()), 0.45, 0.55);
    }

    [Fact]
    public void The_original_image_buffer_is_never_modified_by_analysis()
    {
        var image = ReconstructionFixtures.Shapes();
        var before = (byte[])image.Bgra32.Clone();
        new GeometryAnalyzer(ReconstructionFixtures.Barcodes).Analyze(image);
        Assert.Equal(before, image.Bgra32);
    }
}
