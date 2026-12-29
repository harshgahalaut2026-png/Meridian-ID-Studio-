using System.Text;
using Meridian.Core.Barcode;
using Meridian.Core.Batch;
using Meridian.Core.Design;
using Meridian.Core.Models;
using Meridian.Core.Printing;
using Meridian.Core.Records;
using Meridian.Core.Rendering;
using Xunit;

namespace Meridian.Tests;

public partial class BatchTests
{
    private sealed class Renderer : ICardImageRenderer
    {
        public string? FailText { get; init; }

        public Task<byte[]> RenderPngAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default) =>
            Task.FromResult(Bytes(design, side));
        public Task<byte[]> RenderJpegAsync(CardDesign design, CardSide side, int dpi, bool strict, int quality, CancellationToken ct = default) =>
            Task.FromResult(Bytes(design, side));
        public Task<RawImage> RenderRawAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default)
        {
            Bytes(design, side);
            return Task.FromResult(new RawImage(1, 1, new byte[] { 0, 0, 0, 255 }));
        }

        private byte[] Bytes(CardDesign design, CardSide side)
        {
            var text = design.GetSurface(side).Elements.OfType<TextElement>().FirstOrDefault()?.Text ?? string.Empty;
            if (text == FailText) throw new CardRenderException("boom");
            return Encoding.UTF8.GetBytes(text);
        }
    }

    private sealed class Composer : ISheetComposer
    {
        public List<int> Placed { get; } = new();
        public Task<RawImage> ComposeAsync(SheetPage page, SheetGrid grid, SheetSettings settings, Func<int, CardDesign> designFor, CancellationToken ct)
        {
            Placed.AddRange(page.Placements.Select(p => p.RecordIndex));
            return Task.FromResult(new RawImage(1, 1, new byte[] { 255, 255, 255, 255 }));
        }
    }

    private static BatchRequest Request(string root, int records)
    {
        var rows = Enumerable.Range(1, records).Select(i => new[] { $"{100 + i}", $"Student {i}" }).ToArray();
        var design = CardTestData.Design(CardTestData.Text("", "Name"));
        return new BatchRequest
        {
            Design = design, Mapping = new ColumnMapping(), Table = new TabularData(new[] { "Roll", "Name" }, rows),
            RecordIndices = Enumerable.Range(0, records).ToList(), OutputRoot = root,
            NameColumns = new[] { "Roll", "Name" }, Png = true, Sheets = true,
            Sheet = SheetPresets.Fit(design.Size, 8, new SheetSettings())!
        };
    }

    [Fact]
    public async Task Fifty_records_give_fifty_cards_and_seven_sheets_with_each_record_once()
    {
        using var dir = new TempDir();
        var composer = new Composer();
        var result = await new BatchRunner(new Renderer(), composer).RunAsync(Request(dir.Path, 50));

        Assert.Equal(50, result.Succeeded);
        Assert.Equal(50, result.IndividualFiles);
        Assert.Equal(7, result.SheetPages);
        Assert.Equal(Enumerable.Range(0, 50), composer.Placed);
        var first = Path.Combine(dir.Path, "Individual Cards", "101_Student_1.png");
        Assert.Equal("Student 1", File.ReadAllText(first));
        Assert.True(File.Exists(Path.Combine(dir.Path, "Print Sheets", "ID_Cards_A4_8_in_1.pdf")));
        Assert.True(File.Exists(result.ReportPath));
    }

    [Fact]
    public async Task A_failed_record_is_reported_and_left_off_the_sheets()
    {
        using var dir = new TempDir();
        var composer = new Composer();
        var request = Request(dir.Path, 3) with { Jpeg = true, CombinedPdf = true };
        var result = await new BatchRunner(new Renderer { FailText = "Student 2" }, composer).RunAsync(request);

        Assert.Equal(2, result.Succeeded);
        Assert.Equal(1, result.Records.Single(r => !r.Success).RecordIndex);
        Assert.Equal(new[] { 0, 2 }, composer.Placed);
        Assert.Equal(4, result.IndividualFiles);
        Assert.True(File.Exists(Path.Combine(dir.Path, "PDF Exports", "Individual_ID_Cards.pdf")));
    }

    [Fact]
    public async Task A_second_run_does_not_overwrite_the_first()
    {
        using var dir = new TempDir();
        var runner = new BatchRunner(new Renderer(), new Composer());
        await runner.RunAsync(Request(dir.Path, 2));
        await runner.RunAsync(Request(dir.Path, 2));
        Assert.Equal(4, Directory.GetFiles(Path.Combine(dir.Path, "Individual Cards")).Length);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(dir.Path, "Print Sheets")).Length);
    }

    [Fact]
    public async Task Cancelling_leaves_no_sheet_or_partial_file()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await new BatchRunner(new Renderer(), new Composer()).RunAsync(Request(dir.Path, 5), null, cts.Token);
        Assert.True(result.Cancelled);
        Assert.Empty(result.SheetFiles);
        Assert.Empty(Directory.GetFiles(dir.Path, "*.part", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(10)]
    public void Presets_hold_the_requested_count_at_real_card_size(int count)
    {
        var settings = SheetPresets.Fit(CardSize.Cr80, count, new SheetSettings());
        Assert.NotNull(settings);
        var grid = SheetPlanner.CreateGrid(CardSize.Cr80, settings!);
        Assert.Equal(count, grid.CardsPerSheet);
        Assert.Equal(CardSize.Cr80.WidthMm, grid.TrimWidthMm);
        Assert.Equal(CardSize.Cr80.HeightMm, grid.TrimHeightMm);
    }

    [Fact]
    public void A_preset_that_cannot_fit_returns_null() =>
        Assert.Null(SheetPresets.Fit(new CardSize(150, 100), 12, new SheetSettings()));

    [Fact]
    public void Preflight_reports_a_missing_photo_and_a_relative_output_folder()
    {
        using var dir = new TempDir();
        var design = CardTestData.Design(new ImageElement { Name = "p", BoundField = "Photo", Width = 20, Height = 20 });
        var request = Request(dir.Path, 1) with
        {
            Design = design, Table = new TabularData(new[] { "Photo" }, new[] { new[] { "missing.jpg" } }),
            ImageBaseDirectory = dir.Path, NameColumns = Array.Empty<string>()
        };
        var result = BatchPreflight.Check(request);
        Assert.False(result.CanStart);
        Assert.Single(result.RecordErrors);
        Assert.Contains(BatchPreflight.Check(request with { OutputRoot = "relative" }).Problems, p => p.Contains("full path"));
    }

    [Fact]
    public void Absolute_photo_paths_are_followed_only_when_allowed()
    {
        using var dir = new TempDir();
        var photo = dir.File("a.png");
        File.WriteAllBytes(photo, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        var design = CardTestData.Design(new ImageElement { Name = "p", BoundField = "Photo", Width = 20, Height = 20 });
        var record = RecordBinder.GetRecord(new TabularData(new[] { "Photo" }, new[] { new[] { photo } }), 0);

        Assert.Single(RecordBinder.Bind(design, new ColumnMapping(), record, dir.Path).Issues);
        Assert.Empty(RecordBinder.Bind(design, new ColumnMapping(), record, dir.Path, allowAbsolutePaths: true).Issues);
    }
}
