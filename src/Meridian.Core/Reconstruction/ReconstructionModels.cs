using Meridian.Core.Barcode;

namespace Meridian.Core.Reconstruction;

public enum DetectedKind
{
    Text,
    Rectangle,
    Ellipse,
    Line,
    Photo,
    /// <summary>Logo or decorative graphic that is kept as a cropped image.</summary>
    Graphic,
    /// <summary>A text-like region that no text engine has read. Kept as an image and flagged.</summary>
    TextRegion,
    /// <summary>A barcode/QR code that was decoded; rebuilt as a native code object.</summary>
    Code
}

/// <summary>Where an analysis may run. Cloud processing always needs explicit consent for each upload.</summary>
public enum ProcessingMode { Offline, Cloud, Automatic }

/// <summary>One thing found in the image. Coordinates are pixels of the analysed (rotated) source image.</summary>
public sealed record DetectedElement
{
    public DetectedKind Kind { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double RotationDeg { get; init; }
    /// <summary>0 to 1, detector score. Not a measured accuracy.</summary>
    public double Confidence { get; init; }
    /// <summary>"geometry", "colour-segmentation", "ocr", "cloud-text", "barcode-decoded"...</summary>
    public string Method { get; init; } = string.Empty;
    public string? Text { get; init; }
    public double FontSizePx { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public string Alignment { get; init; } = "left";
    /// <summary>Text colour, or the main colour of the object.</summary>
    public string? ColorHex { get; init; }
    public string? FillHex { get; init; }
    public string? StrokeHex { get; init; }
    public double StrokeWidthPx { get; init; }
    public string? CodeData { get; init; }
    public string? CodeFormat { get; init; }
    public bool NeedsReview { get; init; }
    public string? Note { get; init; }

    public int Right => X + Width;
    public int Bottom => Y + Height;
}

public sealed record AnalysisResult(
    int ImageWidth, int ImageHeight, string BackgroundHex,
    IReadOnlyList<DetectedElement> Elements, IReadOnlyList<string> Warnings, string ModeUsed)
{
    public AnalysisResult With(IReadOnlyList<DetectedElement> elements, IReadOnlyList<string> warnings, string? modeUsed = null) =>
        this with { Elements = elements, Warnings = warnings, ModeUsed = modeUsed ?? ModeUsed };
}

public sealed class ReconstructionException : Exception
{
    public ReconstructionException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Counts and honest wording for what a reconstruction actually produced.</summary>
public sealed record ReconstructionReport(
    int DetectedElements,
    int TextObjects,
    int ShapeObjects,
    int ImageObjects,
    int CodeObjects,
    int UncertainElements,
    IReadOnlyList<string> ManualCorrections,
    IReadOnlyList<string> Warnings,
    string ModeUsed)
{
    public int EditableObjects => TextObjects + ShapeObjects + CodeObjects;

    /// <summary>True when nothing editable was recovered, i.e. the result is only pictures.</summary>
    public bool IsFlattened => EditableObjects == 0;

    public string Summary
    {
        get
        {
            if (DetectedElements == 0) return "No elements were detected. Nothing was added.";
            if (IsFlattened) return $"Not editable: only {ImageObjects} image region(s) were recovered; no text, shape or code could be rebuilt.";
            return $"{TextObjects} editable text, {ShapeObjects} shape(s), {CodeObjects} code(s) and {ImageObjects} image region(s). {UncertainElements} need review.";
        }
    }
}

public sealed record ReconstructionOutcome(Design.CardDesign Design, ReconstructionReport Report);
