namespace Meridian.Core.Batch;

public enum OutputType { Card, Png, Jpeg, PdfCard, CombinedPdf, SheetPdf, Report }

/// <summary>Partial: the page is saved inside a PDF that was cut short. Cancelled and Failed: nothing was saved.</summary>
public enum OutputStatus { Complete, Partial, Cancelled, Failed }

/// <summary>One output of one job. Multi-page PDFs have one entry per page, sharing the path.</summary>
public sealed record OutputEntry(string Path, OutputType Type, IReadOnlyList<int> RecordIds, string Side, int PageNumber,
    OutputStatus Status, string? Error = null)
{
    public bool Saved => Status is OutputStatus.Complete or OutputStatus.Partial;
}
