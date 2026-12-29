using Meridian.Core.Printing;
using Meridian.Core.Rendering;

namespace Meridian.Core.Projects;

/// <summary>
/// Export and print choices stored with the project (added in 1.0.0; optional, so older projects load unchanged).
/// Everything is a plain value so the record compares by value and a project only looks edited when a choice really changed.
/// </summary>
public sealed record OutputSettings
{
    public CardImageFormat Format { get; init; } = CardImageFormat.Png;
    public int Dpi { get; init; } = 300;
    public ExportSides Sides { get; init; } = ExportSides.Front;
    public int JpegQuality { get; init; } = 92;
    public bool TransparentBackground { get; init; }
    public bool CombinePdf { get; init; } = true;
    public string? OutputFolder { get; init; }
    /// <summary>Spreadsheet column used to name the files; null means numbered file names.</summary>
    public string? NameColumn { get; init; }
    public SheetSettings Sheet { get; init; } = new();
}
