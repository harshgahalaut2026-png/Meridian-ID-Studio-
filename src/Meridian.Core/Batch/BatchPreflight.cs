using Meridian.Core.Design;
using Meridian.Core.Printing;
using Meridian.Core.Records;

namespace Meridian.Core.Batch;

public sealed record PreflightIssue(int RecordIndex, string Message);

/// <param name="Problems">Errors that stop the whole run.</param>
/// <param name="RecordErrors">Records that will not be generated.</param>
/// <param name="Warnings">Things to review; they do not stop anything.</param>
public sealed record PreflightResult(
    IReadOnlyList<string> Problems, IReadOnlyList<PreflightIssue> RecordErrors, IReadOnlyList<PreflightIssue> Warnings,
    int ValidRecords, int EstimatedSheetPages)
{
    public bool CanStart => Problems.Count == 0 && ValidRecords > 0;
}

public static class BatchPreflight
{
    public static PreflightResult Check(BatchRequest request, CancellationToken ct = default)
    {
        var problems = new List<string>();
        var errors = new List<PreflightIssue>();
        var warnings = new List<PreflightIssue>();

        if (request.RecordIndices.Count == 0) problems.Add("Select at least one record.");
        if (!request.AnyIndividual && !request.Sheets) problems.Add("Select individual cards, printable sheets, or both.");
        if (!request.Design.Size.IsValid) problems.Add("The card size is not valid.");

        var sides = request.Sides switch
        {
            Rendering.ExportSides.Front => new[] { request.Design.Front },
            Rendering.ExportSides.Back => new[] { request.Design.Back },
            _ => new[] { request.Design.Front, request.Design.Back }
        };
        if (!sides.Any(s => s.Elements.Any(e => e.Visible))) problems.Add("The selected card side is empty. Import a background or add fields.");

        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var valid = 0;
        foreach (var index in request.RecordIndices)
        {
            ct.ThrowIfCancellationRequested();
            var record = RecordBinder.GetRecord(request.Table, index);
            var key = string.Join('\u001f', request.Table.Rows[index]);
            if (!seen.TryAdd(key, index)) warnings.Add(new PreflightIssue(index, $"Same data as record {seen[key] + 1}."));

            var error = RecordError(request, record, warnings);
            if (error is null) valid++;
            else errors.Add(new PreflightIssue(index, error));
        }

        var pages = 0;
        if (request.Sheets && valid > 0)
        {
            try
            {
                var grid = SheetPlanner.CreateGrid(request.Design.Size, request.Sheet);
                pages = (valid + grid.CardsPerSheet - 1) / grid.CardsPerSheet;
                if (request.Sides == Rendering.ExportSides.FrontAndBack && Rendering.PngCardSink.HasContent(request.Design.Back)) pages *= 2;
                foreach (var w in grid.Warnings) warnings.Add(new PreflightIssue(-1, w));
            }
            catch (SheetLayoutException ex) { problems.Add(ex.Message); }
        }

        var outputProblem = CheckOutputFolder(request, valid);
        if (outputProblem is not null) problems.Add(outputProblem);
        return new PreflightResult(problems, errors, warnings, valid, pages);
    }

    private static string? RecordError(BatchRequest request, DataRecord record, List<PreflightIssue> warnings)
    {
        var card = RecordBinder.Bind(request.Design, request.Mapping, record, request.ImageBaseDirectory, request.AllowAbsolutePhotoPaths);
        if (card.Issues.Count > 0) return card.Issues[0].Message;

        foreach (var side in new[] { card.Design.Front, card.Design.Back })
            foreach (var element in side.Elements.Where(e => e.Visible))
            {
                if (element is TextElement { BoundField: { Length: > 0 } field, Text.Length: 0 })
                    warnings.Add(new PreflightIssue(record.Index, $"Field '{field}' is empty."));
                if (element is ImageElement { BoundField: { Length: > 0 } } image)
                {
                    if (string.IsNullOrWhiteSpace(image.AssetPath)) return $"No photograph for field '{image.BoundField}'.";
                    if (!LooksLikeImage(image.AssetPath)) return $"'{Path.GetFileName(image.AssetPath)}' is missing, unreadable or not a supported image.";
                }
            }
        return null;
    }

    private static bool LooksLikeImage(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var head = new byte[4];
            if (stream.ReadAtLeast(head, 4, throwOnEndOfStream: false) < 4) return false;
            return (head[0] == 0xFF && head[1] == 0xD8)                                        // JPEG
                || (head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47)  // PNG
                || (head[0] == 0x42 && head[1] == 0x4D)                                        // BMP
                || (head[0] == 0x47 && head[1] == 0x49 && head[2] == 0x46)                     // GIF
                || (head[0] == 0x49 && head[1] == 0x49) || (head[0] == 0x4D && head[1] == 0x4D); // TIFF
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string? CheckOutputFolder(BatchRequest request, int records)
    {
        if (string.IsNullOrWhiteSpace(request.OutputRoot)) return "Choose an output folder.";
        if (!Path.IsPathFullyQualified(request.OutputRoot)) return "The output folder must be a full path.";
        var f = request.Folders;
        foreach (var name in new[] { f.Individual, f.Sheets, f.Pdf, f.Report })
            if (string.IsNullOrWhiteSpace(name) || Rendering.OutputNamer.Sanitize(name, "?") != name)
                return $"'{name}' is not a valid folder name.";
        try
        {
            Directory.CreateDirectory(request.OutputRoot);
            var probe = Path.Combine(request.OutputRoot, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "The output folder cannot be written: " + ex.Message;
        }
        try
        {
            // rough upper estimate: about 1.5 bytes per card pixel per output format
            var (w, h) = Rendering.CardRenderMath.PixelSize(request.Design.Size, request.Dpi);
            var formats = (request.Png ? 1 : 0) + (request.Jpeg ? 1 : 0) + (request.PdfPerCard ? 1 : 0) + (request.CombinedPdf ? 1 : 0) + (request.Sheets ? 1 : 0);
            var need = (long)(w * (double)h * 1.5 * Math.Max(1, records) * formats * (request.Sides == Rendering.ExportSides.FrontAndBack ? 2 : 1));
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(request.OutputRoot))!);
            if (drive.IsReady && drive.AvailableFreeSpace < need)
                return $"Not enough free space: about {need / 1_048_576:N0} MB may be needed.";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { /* not detectable (network share) */ }
        return null;
    }
}
