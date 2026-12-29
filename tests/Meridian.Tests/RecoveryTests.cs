using Meridian.Core.Barcode;
using Meridian.Core.Batch;
using Meridian.Core.Models;
using Meridian.Core.Pdf;
using Meridian.Core.Printing;
using Meridian.Core.Rendering;
using Xunit;

namespace Meridian.Tests;

public partial class BatchTests
{
    private sealed class FailingComposer(int after) : ISheetComposer
    {
        private int _pages;
        public Task<RawImage> ComposeAsync(SheetPage page, SheetGrid grid, SheetSettings settings, Func<int, Meridian.Core.Design.CardDesign> designFor, CancellationToken ct) =>
            _pages++ == after ? throw new IOException("page failed") : Task.FromResult(new RawImage(1, 1, new byte[] { 255, 255, 255, 255 }));
    }

    [Fact]
    public async Task Cancel_after_the_final_save_is_complete()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        var result = await new BatchRunner(new Renderer(), new Composer()).RunAsync(Request(dir.Path, 20),
            new Now(p => { if (p.Stage == "Sheets" && p.Done == p.Total) cts.Cancel(); }), cts.Token);
        Assert.False(result.Cancelled);
        Assert.Equal("Complete", result.Outcome);
    }

    [Fact]
    public async Task Cancel_before_the_final_save_is_cancelled()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        var result = await new BatchRunner(new Renderer(), new CancellingComposer(cts, 2)).RunAsync(Request(dir.Path, 20), null, cts.Token);
        Assert.True(result.Cancelled);
        Assert.Equal(2, result.SheetPages);
    }

    [Fact]
    public async Task A_failed_page_keeps_the_earlier_pages_and_is_recorded_on_disk()
    {
        using var dir = new TempDir();
        var jobs = Path.Combine(dir.Path, "jobs");
        var result = await new BatchRunner(new Renderer(), new FailingComposer(1))
            .RunAsync(Request(dir.Path, 20) with { JournalDirectory = jobs });

        Assert.Equal(1, result.SheetPages);
        Assert.NotNull(result.SheetError);
        Assert.Contains("(incomplete)", Assert.Single(result.SheetFiles));
        var job = Assert.Single(JobRecovery.LoadAll(jobs));
        Assert.Equal("Partial", job.Status);
        Assert.Equal(result.Outputs.Count, job.Outputs.Count);
    }

    [Fact]
    public void An_interrupted_job_is_recovered_and_only_its_temp_is_deleted()
    {
        using var dir = new TempDir();
        var jobs = Path.Combine(dir.Path, "jobs");
        var done = dir.File("done.png");
        var temp = dir.File("next.png.part");
        var other = dir.File("other.part");
        foreach (var f in new[] { done, temp, other }) File.WriteAllText(f, "x");
        using (var journal = JobJournal.Create(jobs, dir.Path, new[] { 0, 1 }))
        {
            journal.Sync(new[] { new OutputEntry(done, OutputType.Png, new[] { 0 }, "Front", 0, OutputStatus.Complete) });
            journal.Record(0, true);
            journal.Temp(temp);
        }
        File.AppendAllText(Directory.GetFiles(jobs).Single(), "{\"Kind\":\"end\",\"Te");

        var job = Assert.Single(JobRecovery.LoadAll(jobs));
        Assert.Equal(("Interrupted", 1, 1), (job.Status, job.CompletedCards, job.UnprocessedCards));
        Assert.Equal(temp, Assert.Single(job.Temps));
        Assert.Empty(JobRecovery.DeleteTemps(job));
        Assert.True(File.Exists(done) && File.Exists(other) && !File.Exists(temp));
    }

    private sealed class FailOnce : MemoryStream
    {
        public bool Fail { get; set; }
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Fail) { Fail = false; base.Write(buffer, offset, count / 2); throw new IOException("disk full"); }
            base.Write(buffer, offset, count);
        }
    }

    [Fact]
    public void A_half_written_pdf_page_is_removed()
    {
        var stream = new FailOnce();
        var pdf = new PdfStreamWriter(stream, leaveOpen: true);
        pdf.AddBgraPage(10, 10, 1, 1, new byte[] { 0, 0, 0, 255 });
        var length = stream.Length;
        stream.Fail = true;
        Assert.Throws<IOException>(() => pdf.AddBgraPage(10, 10, 1, 1, new byte[] { 0, 0, 0, 255 }));
        Assert.Equal(length, stream.Length);
        pdf.Finish();
        Assert.Equal(1, pdf.PageCount);
    }
}
