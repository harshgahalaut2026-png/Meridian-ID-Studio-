using System.Text;
using Meridian.Core.Design;
using Meridian.Core.Pdf;
using Meridian.Core.Printing;
using Meridian.Core.Records;
using Meridian.Core.Rendering;

namespace Meridian.Core.Batch;

/// <summary>
/// Runs one batch: individual files first (record by record), then the printable sheets from the records that succeeded,
/// then the report. A failed record never stops the run and never appears on a sheet.
/// </summary>
public sealed class BatchRunner
{
    private readonly ICardImageRenderer _renderer;
    private readonly ISheetComposer _composer;
    private readonly Func<Task> _yield;

    /// <param name="yield">Called between records and pages so a UI thread can stay responsive.</param>
    public BatchRunner(ICardImageRenderer renderer, ISheetComposer composer, Func<Task>? yield = null)
    {
        _renderer = renderer; _composer = composer; _yield = yield ?? (() => Task.CompletedTask);
    }

    public async Task<BatchResult> RunAsync(BatchRequest request, IProgress<BatchProgress>? progress = null, CancellationToken ct = default)
    {
        var records = new List<BatchRecordResult>();
        var outputs = new List<OutputEntry>();
        var combinedPages = new List<(int Record, string Side)>();
        using var journal = JobJournal.Create(request.JournalDirectory, request.OutputRoot, request.RecordIndices);
        var designs = new Dictionary<int, CardDesign>();
        var sheetFiles = new List<string>();
        var sheetPages = 0;
        string? sheetError = null;
        var cancelled = false;
        var individualDir = Path.Combine(request.OutputRoot, request.Folders.Individual);
        var pdfDir = Path.Combine(request.OutputRoot, request.Folders.Pdf);

        string? NameFor(int index)
        {
            var parts = new List<string>();
            foreach (var column in request.NameColumns)
                if (RecordBinder.GetRecord(request.Table, index).Values.TryGetValue(column, out var v) && !string.IsNullOrWhiteSpace(v))
                    parts.Add(v.Trim().Replace(' ', '_'));
            return parts.Count == 0 ? null : string.Join('_', parts);
        }

        ExportCardSink Sink(string dir, CardImageFormat format, bool combine) => new(
            _renderer, new CardOutputOptions(dir, format, request.Dpi, request.Sides, CombinePdf: combine, CombinedPdfName: "Individual_ID_Cards"), NameFor)
            { TempCreated = journal.Temp };

        var sinks = new List<ExportCardSink>();
        ExportCardSink? combined = null;
        if (request.Png) sinks.Add(Sink(individualDir, CardImageFormat.Png, false));
        if (request.Jpeg) sinks.Add(Sink(individualDir, CardImageFormat.Jpeg, false));
        if (request.PdfPerCard) sinks.Add(Sink(individualDir, CardImageFormat.Pdf, false));
        // last, so a record that failed in another format never gets a page here
        if (request.CombinedPdf) sinks.Add(combined = Sink(pdfDir, CardImageFormat.Pdf, true));

        try
        {
            var total = request.RecordIndices.Count;
            foreach (var index in request.RecordIndices)
            {
                ct.ThrowIfCancellationRequested();
                var before = sinks.Select(s => s.WrittenFiles.Count).ToList();
                List<string> NewFiles() => sinks.SelectMany((s, i) => s.WrittenFiles.Skip(before[i])).ToList();
                try
                {
                    var card = RecordBinder.Bind(request.Design, request.Mapping, RecordBinder.GetRecord(request.Table, index),
                        request.ImageBaseDirectory, request.AllowAbsolutePhotoPaths);
                    if (card.Issues.Count > 0) throw new CardRenderException(card.Issues[0].Message);
                    if (card.Design.Front.Elements.Concat(card.Design.Back.Elements)
                        .Any(e => e is ImageElement { Visible: true, BoundField.Length: > 0 } i && string.IsNullOrWhiteSpace(i.AssetPath)))
                        throw new CardRenderException("The photograph is missing.");

                    if (sinks.Count == 0)
                    {
                        // sheets only: prove the card can be drawn before it is given a place on a sheet
                        foreach (var side in PngCardSink.SidesFor(card.Design, request.Sides))
                            await _renderer.RenderRawAsync(card.Design, side, 72, strict: true, ct).ConfigureAwait(true);
                    }
                    foreach (var sink in sinks) await sink.WriteAsync(card, ct).ConfigureAwait(true);
                    designs[index] = card.Design;
                    var sideNames = PngCardSink.SidesFor(card.Design, request.Sides).Select(s => s.ToString()).ToList();
                    foreach (var file in NewFiles())
                    {
                        var ext = Path.GetExtension(file).ToLowerInvariant();
                        var type = ext == ".png" ? OutputType.Png : ext == ".pdf" ? OutputType.PdfCard : OutputType.Jpeg;
                        var side = type == OutputType.PdfCard || sideNames.Count == 1 ? string.Join(" and ", sideNames)
                            : Path.GetFileNameWithoutExtension(file).EndsWith("_back", StringComparison.Ordinal) ? "Back" : "Front";
                        outputs.Add(new OutputEntry(file, type, new[] { index }, side, 0, OutputStatus.Complete));
                    }
                    if (combined is not null) combinedPages.AddRange(sideNames.Select(s => (index, s)));
                    records.Add(new BatchRecordResult(index, true, "OK", NewFiles()));
                }
                catch (OperationCanceledException)
                {
                    foreach (var file in NewFiles()) TryDelete(file);
                    throw;
                }
                catch (Exception ex)
                {
                    foreach (var file in NewFiles()) TryDelete(file);
                    records.Add(new BatchRecordResult(index, false, ex.Message, Array.Empty<string>()));
                    outputs.Add(new OutputEntry(string.Empty, OutputType.Card, new[] { index }, string.Empty, 0, OutputStatus.Failed, ex.Message));
                }
                journal.Sync(outputs);
                journal.Record(index, records[^1].Success);
                progress?.Report(new BatchProgress("Cards", records.Count, total, designs.Count, records.Count - designs.Count, index));
                await _yield().ConfigureAwait(true);
            }

            await FinishCombined(false).ConfigureAwait(true);
            journal.Sync(outputs);

            if (request.Sheets && designs.Count > 0)
            {
                try
                {
                    await WriteSheetsAsync(request, designs, sheetFiles, outputs, journal, records.Count - designs.Count, progress, ct).ConfigureAwait(true);
                    sheetError = outputs.FirstOrDefault(o => o.Type == OutputType.SheetPdf && o.Status == OutputStatus.Failed)?.Error;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    sheetError = ex.Message;
                    outputs.Add(new OutputEntry(string.Empty, OutputType.SheetPdf, designs.Keys.ToList(), string.Empty, 0, OutputStatus.Failed, ex.Message));
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            await FinishCombined(true).ConfigureAwait(true);
            foreach (var index in request.RecordIndices.Where(i => records.All(x => x.RecordIndex != i)))
                outputs.Add(new OutputEntry(string.Empty, OutputType.Card, new[] { index }, string.Empty, 0, OutputStatus.Cancelled));
            if (request.Sheets && !outputs.Any(o => o.Type == OutputType.SheetPdf))
                outputs.Add(new OutputEntry(string.Empty, OutputType.SheetPdf, Array.Empty<int>(), string.Empty, 0, OutputStatus.Cancelled));
        }
        finally
        {
            foreach (var sink in sinks) sink.Dispose();
        }

        var individualFiles = outputs.Count(o => o.Saved && o.Type is OutputType.Png or OutputType.Jpeg or OutputType.PdfCard);
        sheetPages = outputs.Count(o => o.Saved && o.Type == OutputType.SheetPdf);
        var report = WriteReport(request, records, sheetFiles, cancelled, sheetError);
        if (report.Length > 0) outputs.Add(new OutputEntry(report, OutputType.Report, Array.Empty<int>(), string.Empty, 0, OutputStatus.Complete));
        var result = new BatchResult(records, sheetFiles, sheetPages, individualFiles, report, cancelled, sheetError)
            { Outputs = outputs, Selected = request.RecordIndices.Count };
        journal.Sync(outputs);
        journal.End(result.Outcome);
        return result with { JournalError = journal.Error };

        // the combined PDF is closed exactly once; a failure here must not lose the rest of the results
        async Task FinishCombined(bool incomplete)
        {
            if (combined is null || combinedPages.Count == 0) return;
            var count = combined.WrittenFiles.Count;
            var path = string.Empty;
            var status = incomplete ? OutputStatus.Partial : OutputStatus.Complete;
            string? error = null;
            try
            {
                await combined.CompleteAsync(incomplete).ConfigureAwait(true);
                path = combined.WrittenFiles.Skip(count).FirstOrDefault() ?? string.Empty;
                if (path.Length == 0) return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status = OutputStatus.Failed; error = ex.Message; }
            for (var i = 0; i < combinedPages.Count; i++)
                outputs.Add(new OutputEntry(path, OutputType.CombinedPdf, new[] { combinedPages[i].Record }, combinedPages[i].Side, i + 1, status, error));
            combinedPages.Clear();
        }
    }

    private async Task WriteSheetsAsync(BatchRequest request, Dictionary<int, CardDesign> designs, List<string> written,
        List<OutputEntry> outputs, JobJournal journal, int failed, IProgress<BatchProgress>? progress, CancellationToken ct)
    {
        var grid = SheetPlanner.CreateGrid(request.Design.Size, request.Sheet);
        var backs = request.Sides == ExportSides.FrontAndBack && PngCardSink.HasContent(request.Design.Back);
        var duplex = request.Sheet.Duplex == DuplexMode.None ? DuplexMode.LongEdge : request.Sheet.Duplex;
        var settings = request.Sheet with { PrintBacks = backs, Duplex = backs ? duplex : DuplexMode.None, Dpi = request.Dpi };
        var indices = request.RecordIndices.Where(designs.ContainsKey).ToList();
        var pages = SheetPlanner.Paginate(indices.Count, grid, settings, indices);
        if (request.Sides == ExportSides.Back) pages = pages.Select(p => p with { Side = CardSide.Back }).ToList();

        var stem = $"ID_Cards_{(request.Sheet.Paper.Name.StartsWith("Custom", StringComparison.Ordinal) ? "Custom" : request.Sheet.Paper.Name)}_{grid.CardsPerSheet}_in_1";
        var groups = backs && request.SeparateSheetSides
            ? new[] { (Stem: stem + "_front", Pages: pages.Where(p => p.Side == CardSide.Front).ToList()), (Stem: stem + "_back", Pages: pages.Where(p => p.Side == CardSide.Back).ToList()) }
            : new[] { (Stem: request.Sides == ExportSides.Back ? stem + "_back" : stem, Pages: pages.ToList()) };

        var dir = Path.Combine(request.OutputRoot, request.Folders.Sheets);
        Directory.CreateDirectory(dir);
        var namer = new OutputNamer(dir);
        var done = 0;
        var skipped = false;
        foreach (var group in groups)
        {
            if (ct.IsCancellationRequested)
            {
                skipped = true;
                outputs.Add(new OutputEntry(string.Empty, OutputType.SheetPdf, Array.Empty<int>(), group.Pages.FirstOrDefault()?.Side.ToString() ?? "", 0, OutputStatus.Cancelled));
                continue;
            }
            var path = namer.Reserve(group.Stem, new[] { string.Empty }, ".pdf", "sheets")[0];
            var temp = path + ".part";
            var saved = new List<SheetPage>();
            var cancelled = false;
            var keepTemp = false;
            string? error = null;
            journal.Temp(temp);
            try
            {
                using (var pdf = new PdfStreamWriter(new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None), group.Stem))
                {
                    try
                    {
                        foreach (var page in group.Pages)
                        {
                            ct.ThrowIfCancellationRequested();
                            var image = await _composer.ComposeAsync(page, grid, settings, i => designs[i], ct).ConfigureAwait(true);
                            pdf.AddBgraPage(grid.PageWidthMm, grid.PageHeightMm, image.Width, image.Height, image.Bgra32);
                            saved.Add(page);
                            progress?.Report(new BatchProgress("Sheets", ++done, pages.Count, designs.Count, failed, -1));
                            await _yield().ConfigureAwait(true);
                        }
                    }
                    catch (OperationCanceledException) { cancelled = true; }
                    catch (Exception ex) { error = ex.Message; }   // keep the pages that were finished
                    if (saved.Count > 0) pdf.Finish();
                }
                if (saved.Count > 0)
                {
                    var partial = saved.Count < group.Pages.Count;
                    if (partial) path = namer.Reserve(group.Stem + " (incomplete)", new[] { string.Empty }, ".pdf", "sheets")[0];
                    try { File.Move(temp, path); }
                    catch { keepTemp = true; journal.Keep(temp); throw; }
                    written.Add(path);
                    for (var p = 0; p < saved.Count; p++)
                        outputs.Add(new OutputEntry(path, OutputType.SheetPdf, saved[p].Placements.Select(x => x.RecordIndex).ToList(),
                            saved[p].Side.ToString(), p + 1, partial ? OutputStatus.Partial : OutputStatus.Complete));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                error = keepTemp
                    ? $"{saved.Count} finished page(s) could not be renamed. The PDF is kept as {temp}. {ex.Message}"
                    : $"{saved.Count} finished page(s) were lost: the PDF could not be completed. {ex.Message}";
                saved.Clear();
            }
            finally { if (!keepTemp) TryDelete(temp); }
            // every page that was not saved is listed with its records
            for (var p = saved.Count; p < group.Pages.Count && (cancelled || error is not null); p++)
                outputs.Add(new OutputEntry(string.Empty, OutputType.SheetPdf, group.Pages[p].Placements.Select(x => x.RecordIndex).ToList(),
                    group.Pages[p].Side.ToString(), p + 1, error is null ? OutputStatus.Cancelled : OutputStatus.Failed, error));
            skipped |= cancelled && saved.Count < group.Pages.Count;
            journal.Sync(outputs);
        }
        // Completion boundary: once every requested page is saved, a later cancel request no longer applies.
        if (skipped) throw new OperationCanceledException(ct);
    }

    private static string WriteReport(BatchRequest request, List<BatchRecordResult> records, List<string> sheets, bool cancelled, string? sheetError)
    {
        var sb = new StringBuilder("Record,Status,Message,Files\r\n");
        var byIndex = records.ToDictionary(r => r.RecordIndex);
        foreach (var index in request.RecordIndices)
        {
            if (byIndex.TryGetValue(index, out var r))
                sb.Append(index + 1).Append(',').Append(r.Success ? "Success" : "Failed").Append(',').Append(Csv(r.Message)).Append(',')
                  .Append(Csv(string.Join("; ", r.Files.Select(Path.GetFileName)))).Append("\r\n");
            else sb.Append(index + 1).Append(",Not processed,Cancelled,\r\n");
        }
        foreach (var sheet in sheets) sb.Append(",Sheet PDF,,").Append(Csv(Path.GetFileName(sheet))).Append("\r\n");
        if (sheetError is not null) sb.Append(",Sheet error,").Append(Csv(sheetError)).Append(",\r\n");
        if (cancelled) sb.Append(",Run cancelled,,\r\n");

        try
        {
            var dir = Path.Combine(request.OutputRoot, request.Folders.Report);
            Directory.CreateDirectory(dir);
            var path = new OutputNamer(dir).Reserve("Generation_Report", new[] { string.Empty }, ".csv", "report")[0];
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return string.Empty; }
    }

    // Leading = + - @ would be run as a formula by spreadsheet programs.
    private static string Csv(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".IndexOf(value[0]) >= 0) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
