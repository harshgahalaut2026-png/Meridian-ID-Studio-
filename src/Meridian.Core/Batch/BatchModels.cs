using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Models;
using Meridian.Core.Printing;
using Meridian.Core.Records;
using Meridian.Core.Rendering;

namespace Meridian.Core.Batch;

public sealed record BatchFolders(
    string Individual = "Individual Cards", string Sheets = "Print Sheets",
    string Pdf = "PDF Exports", string Report = "Generation Report");

/// <summary>Everything needed for one bulk run: individual files, printable sheets, or both.</summary>
public sealed record BatchRequest
{
    /// <summary>Folder for the on-disk job record; null keeps none.</summary>
    public string? JournalDirectory { get; init; }

    public required CardDesign Design { get; init; }
    public required ColumnMapping Mapping { get; init; }
    public required TabularData Table { get; init; }
    public required IReadOnlyList<int> RecordIndices { get; init; }
    public required string OutputRoot { get; init; }
    public string? ImageBaseDirectory { get; init; }
    public bool AllowAbsolutePhotoPaths { get; init; }
    public BatchFolders Folders { get; init; } = new();
    /// <summary>Columns whose values are joined with "_" to name each card file.</summary>
    public IReadOnlyList<string> NameColumns { get; init; } = Array.Empty<string>();
    public bool Png { get; init; }
    public bool Jpeg { get; init; }
    public bool PdfPerCard { get; init; }
    public bool CombinedPdf { get; init; }
    public bool Sheets { get; init; }
    public SheetSettings Sheet { get; init; } = new();
    public ExportSides Sides { get; init; } = ExportSides.Front;
    /// <summary>Front-and-back sheets only: write fronts and backs to two PDFs instead of one alternating duplex PDF.</summary>
    public bool SeparateSheetSides { get; init; }
    public int Dpi { get; init; } = 300;

    public bool AnyIndividual => Png || Jpeg || PdfPerCard || CombinedPdf;
}

/// <summary>Draws one printable sheet to pixels. The WPF implementation reuses the print-preview renderer.</summary>
public interface ISheetComposer
{
    Task<RawImage> ComposeAsync(SheetPage page, SheetGrid grid, SheetSettings settings, Func<int, CardDesign> designFor, CancellationToken ct);
}

public sealed record BatchProgress(string Stage, int Done, int Total, int Succeeded, int Failed, int CurrentRecord);

public sealed record BatchRecordResult(int RecordIndex, bool Success, string Message, IReadOnlyList<string> Files);

public sealed record BatchResult(
    IReadOnlyList<BatchRecordResult> Records, IReadOnlyList<string> SheetFiles, int SheetPages,
    int IndividualFiles, string ReportPath, bool Cancelled, string? SheetError)
{
    public int Succeeded => Records.Count(r => r.Success);
    public int Failed => Records.Count(r => !r.Success);

    /// <summary>Everything this job produced or planned. Built by the job itself, never by reading the folder.</summary>
    public IReadOnlyList<OutputEntry> Outputs { get; init; } = Array.Empty<OutputEntry>();
    public int Selected { get; init; }
    public string? JournalError { get; init; }
    /// <summary>Cards that are in at least one saved output.</summary>
    public int CompletedCards => Outputs.Where(o => o.Saved && o.Type != OutputType.Report).SelectMany(o => o.RecordIds).Distinct().Count();
    public int FailedCards => Failed;
    public int UnprocessedCards => Math.Max(0, Selected - CompletedCards - FailedCards);
    public string Outcome => Cancelled ? "Cancelled" : CompletedCards == 0 ? "Failed"
        : FailedCards > 0 || SheetError is not null || Outputs.Any(o => o.Status != OutputStatus.Complete) ? "Partial" : "Complete";
}
