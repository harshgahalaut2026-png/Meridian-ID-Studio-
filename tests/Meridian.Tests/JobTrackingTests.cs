using Meridian.Core.Barcode;
using Meridian.Core.Batch;
using Meridian.Core.Models;
using Meridian.Core.Printing;
using Meridian.Core.Rendering;
using Xunit;

namespace Meridian.Tests;

public partial class BatchTests
{
    private sealed class CancellingComposer(CancellationTokenSource cts, int after) : ISheetComposer
    {
        private int _pages;
        public Task<RawImage> ComposeAsync(SheetPage page, SheetGrid grid, SheetSettings settings, Func<int, Meridian.Core.Design.CardDesign> designFor, CancellationToken ct)
        {
            if (_pages++ == after) { cts.Cancel(); ct.ThrowIfCancellationRequested(); }
            return Task.FromResult(new RawImage(1, 1, new byte[] { 255, 255, 255, 255 }));
        }
    }

    private sealed class Now(Action<BatchProgress> action) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => action(value);
    }

    [Fact]
    public async Task Manifest_ignores_unrelated_files_and_counts_failures()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "Individual Cards"));
        var other = Path.Combine(dir.Path, "Individual Cards", "other.png");
        File.WriteAllText(other, "x");
        var result = await new BatchRunner(new Renderer { FailText = "Student 2" }, new Composer()).RunAsync(Request(dir.Path, 3));

        Assert.DoesNotContain(result.Outputs, o => o.Path == other);
        Assert.Equal((2, 1, 0), (result.CompletedCards, result.FailedCards, result.UnprocessedCards));
    }

    [Fact]
    public async Task Cancel_during_cards_keeps_finished_cards()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        var result = await new BatchRunner(new Renderer(), new Composer())
            .RunAsync(Request(dir.Path, 5), new Now(p => { if (p.Done == 2) cts.Cancel(); }), cts.Token);

        Assert.Equal((2, 0, 3), (result.CompletedCards, result.FailedCards, result.UnprocessedCards));
        Assert.All(result.Outputs.Where(o => o.Saved), o => Assert.True(File.Exists(o.Path)));
        Assert.Contains(result.Outputs, o => o.Type == OutputType.SheetPdf && o.Status == OutputStatus.Cancelled);
    }

    [Fact]
    public async Task Cancel_during_combined_sheets_keeps_the_finished_page()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        var result = await new BatchRunner(new Renderer(), new CancellingComposer(cts, 1)).RunAsync(Request(dir.Path, 20), null, cts.Token);

        Assert.Equal(1, result.SheetPages);
        Assert.Contains("(incomplete)", Assert.Single(result.SheetFiles));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Cancel_in_back_pdf_keeps_the_finished_front_pdf()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        var request = Request(dir.Path, 8) with { Sides = ExportSides.FrontAndBack, SeparateSheetSides = true };
        var back = request.Design.Back with { Elements = request.Design.Back.Elements.Add(CardTestData.Text("", "Name")) };
        request = request with { Design = request.Design with { Back = back } };
        var result = await new BatchRunner(new Renderer(), new CancellingComposer(cts, 1)).RunAsync(request, null, cts.Token);

        Assert.Equal(1, result.SheetPages);
        Assert.Contains(result.Outputs, o => o.Side == "Front" && o.Status == OutputStatus.Complete && o.Type == OutputType.SheetPdf);
        Assert.Contains(result.Outputs, o => o.Status == OutputStatus.Cancelled && o.Type == OutputType.SheetPdf);
    }

    [Fact]
    public async Task Photo_scan_can_be_cancelled()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PhotoScanner.ScanAsync(dir.Path, true, null, cts.Token));
    }

    [Fact]
    public void Incomplete_steps_are_named()
    {
        var problems = WorkflowCheck.Check(new WorkflowState(true, false, Array.Empty<string>(), 0, false, "", false, false, null));
        Assert.Equal(new[] { 2, 8, 8 }, problems.Select(p => p.Step));
    }
}
