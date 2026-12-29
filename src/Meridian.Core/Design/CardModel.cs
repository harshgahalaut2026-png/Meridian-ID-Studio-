using System.Collections.Immutable;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Meridian.Core.Barcode;

namespace Meridian.Core.Design;

public enum CardSide { Front, Back }

public enum CardOrientation { Landscape, Portrait }

/// <summary>Physical card size in millimetres. All design coordinates in Meridian are millimetres.</summary>
public readonly record struct CardSize(double WidthMm, double HeightMm)
{
    public const double MinMm = 10;
    public const double MaxMm = 500;

    public static readonly CardSize Cr80 = new(85.60, 53.98);      // ISO/IEC 7810 ID-1 (credit card)
    public static readonly CardSize Cr79 = new(83.90, 52.10);
    public static readonly CardSize Cr100 = new(98.50, 67.00);
    public static readonly CardSize Badge4x3 = new(101.60, 76.20);  // 4 x 3 in
    public static readonly CardSize A7 = new(105.00, 74.00);

    public static IReadOnlyList<(string Name, CardSize Size)> Presets { get; } = new (string Name, CardSize Size)[]
    {
        ("CR80 - credit card / standard ID (85.6 x 54 mm)", Cr80),
        ("CR79 - adhesive-back ID (83.9 x 52.1 mm)", Cr79),
        ("CR100 - large ID (98.5 x 67 mm)", Cr100),
        ("Badge 4 x 3 in (101.6 x 76.2 mm)", Badge4x3),
        ("A7 (105 x 74 mm)", A7),
    };

    [JsonIgnore]
    public CardOrientation Orientation => WidthMm >= HeightMm ? CardOrientation.Landscape : CardOrientation.Portrait;

    [JsonIgnore]
    public bool IsValid => WidthMm is >= MinMm and <= MaxMm && HeightMm is >= MinMm and <= MaxMm;

    public CardSize WithOrientation(CardOrientation orientation) =>
        orientation == Orientation ? this : new CardSize(HeightMm, WidthMm);

    public static bool TryCreate(double widthMm, double heightMm, out CardSize size)
    {
        size = new CardSize(widthMm, heightMm);
        return size.IsValid;
    }
}

public static class ColorHex
{
    private static readonly Regex Pattern = new("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$", RegexOptions.Compiled);
    public static bool IsValid(string? value) => value is not null && Pattern.IsMatch(value);
}

public enum HorizontalAlign { Left, Center, Right, Justify }
public enum VerticalAlign { Top, Middle, Bottom }
public enum ImageFit { Fit, Fill, Stretch, None }
public enum ShapeKind { Rectangle, Ellipse, Line }

/// <summary>
/// Immutable design object. Position/size are millimetres of the unrotated box (top-left origin);
/// rotation is clockwise degrees around the box centre. Z-order is the order inside the surface list.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(TextElement), "text")]
[JsonDerivedType(typeof(ImageElement), "image")]
[JsonDerivedType(typeof(ShapeElement), "shape")]
[JsonDerivedType(typeof(BarcodeElement), "barcode")]
public abstract record DesignElement
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = string.Empty;
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; } = 20;
    public double Height { get; init; } = 10;
    public double RotationDeg { get; init; }
    public bool Locked { get; init; }
    public bool Visible { get; init; } = true;
    public Guid? GroupId { get; init; }
    /// <summary>0 (invisible) to 1 (opaque). Added in 1.0.0; older projects load as fully opaque.</summary>
    public double Opacity { get; init; } = 1.0;
    /// <summary>Where this object came from when it was rebuilt from an imported image (1.2.0). Null for hand-made objects; older projects load unchanged.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReconstructionInfo? Source { get; init; }
    [JsonIgnore]
    public abstract string Kind { get; }
}

/// <summary>Provenance of an object rebuilt from an image: how it was found, how sure we are, and which pixels of the source it covers.</summary>
public sealed record ReconstructionInfo
{
    /// <summary>For example "geometry", "ocr", "cloud-text", "barcode-decoded", "image-crop".</summary>
    public string Method { get; init; } = string.Empty;
    /// <summary>0 to 1 as reported by the detector. It is a detector score, not a measured accuracy.</summary>
    public double Confidence { get; init; }
    public int SourceX { get; init; }
    public int SourceY { get; init; }
    public int SourceWidth { get; init; }
    public int SourceHeight { get; init; }
    public bool NeedsReview { get; init; }
    public string? Note { get; init; }
}

public sealed record TextElement : DesignElement
{
    [JsonIgnore]
    public override string Kind => "text";
    public string Text { get; init; } = "Text";
    /// <summary>Optional dataset column bound to this element (resolved during generation).</summary>
    public string? BoundField { get; init; }
    /// <summary>Printed instead when the bound field has no value. Added in 1.3.0.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FallbackText { get; init; }
    public string FontFamily { get; init; } = "Segoe UI";
    public double FontSizePt { get; init; } = 10;
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public string ColorHex { get; init; } = "#000000";
    public HorizontalAlign HorizontalAlign { get; init; } = HorizontalAlign.Left;
    public VerticalAlign VerticalAlign { get; init; } = VerticalAlign.Top;
    public bool Multiline { get; init; } = true;
    public bool Wrap { get; init; } = true;
    public bool AutoSize { get; init; }
    /// <summary>Line spacing as a multiple of the font's normal spacing.</summary>
    public double LineSpacing { get; init; } = 1.0;
    public double LetterSpacingPt { get; init; }
    public string? BoxFillHex { get; init; }
    public string? BoxBorderHex { get; init; }
    public double BoxBorderWidthMm { get; init; }
    public double BoxCornerRadiusMm { get; init; }
    /// <summary>When true, the inline tags &lt;b&gt; &lt;i&gt; &lt;u&gt; &lt;color=#RRGGBB&gt; &lt;size=NN&gt; format parts of the text (see RichTextMarkup).</summary>
    public bool RichText { get; init; }
}

public sealed record ImageElement : DesignElement
{
    [JsonIgnore]
    public override string Kind => "image";
    /// <summary>Linked asset (path relative to the project file when possible). Missing assets are handled at load time.</summary>
    public string? AssetPath { get; init; }
    public string? BoundField { get; init; }
    /// <summary>When the bound field is empty, keep showing <see cref="AssetPath"/> as a placeholder. Added in 1.3.0.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepImageWhenEmpty { get; init; }
    public ImageFit Fit { get; init; } = ImageFit.Fit;
    public double CropLeft { get; init; }
    public double CropTop { get; init; }
    public double CropRight { get; init; }
    public double CropBottom { get; init; }
    public string? BorderColorHex { get; init; }
    public double BorderWidthMm { get; init; }
}

public sealed record ShapeElement : DesignElement
{
    [JsonIgnore]
    public override string Kind => "shape";
    public ShapeKind Shape { get; init; } = ShapeKind.Rectangle;
    public string? FillColorHex { get; init; }
    public string StrokeColorHex { get; init; } = "#000000";
    public double StrokeWidthMm { get; init; } = 0.3;
    public double CornerRadiusMm { get; init; }
}

public sealed record BarcodeElement : DesignElement
{
    [JsonIgnore]
    public override string Kind => "barcode";
    /// <summary>Symbology.Qr makes this a QR code.</summary>
    public BarcodeSymbology Symbology { get; init; } = BarcodeSymbology.Code128;
    public string Content { get; init; } = "123456789";
    public string? BoundField { get; init; }
    public bool ShowText { get; init; } = true;
    public QrErrorCorrection ErrorCorrection { get; init; } = QrErrorCorrection.Medium;
    /// <summary>Colour of the bars/modules. Added in 1.0.0.</summary>
    public string ForegroundHex { get; init; } = "#000000";
    /// <summary>Colour of the background/quiet zone. Empty means transparent.</summary>
    public string BackgroundHex { get; init; } = "#FFFFFF";
}

public sealed record DesignSurface
{
    /// <summary>Back-to-front order: later items are drawn on top.</summary>
    public ImmutableList<DesignElement> Elements { get; init; } = ImmutableList<DesignElement>.Empty;
    /// <summary>Editing aids only: x positions of vertical guides and y positions of horizontal guides, in mm. Never exported.</summary>
    public ImmutableList<double> VerticalGuidesMm { get; init; } = ImmutableList<double>.Empty;
    public ImmutableList<double> HorizontalGuidesMm { get; init; } = ImmutableList<double>.Empty;
    public string BackgroundColorHex { get; init; } = "#FFFFFF";
}

public sealed record CardDesign
{
    public CardSize Size { get; init; } = CardSize.Cr80;
    public DesignSurface Front { get; init; } = new();
    public DesignSurface Back { get; init; } = new();

    public static CardDesign Create(CardSize size) => new() { Size = size };

    public DesignSurface GetSurface(CardSide side) => side == CardSide.Front ? Front : Back;

    public CardDesign WithSurface(CardSide side, DesignSurface surface) =>
        side == CardSide.Front ? this with { Front = surface } : this with { Back = surface };
}
