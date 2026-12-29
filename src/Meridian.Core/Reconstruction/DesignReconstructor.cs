using System.Collections.Immutable;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Design;

namespace Meridian.Core.Reconstruction;

public sealed record ReconstructionOptions(string AssetDirectory, double Dpi = 300, int MaxObjects = 400);

/// <summary>
/// Converts an <see cref="AnalysisResult"/> into a normal Meridian <see cref="CardDesign"/>: text becomes editable text, shapes become native
/// shapes, decoded codes become native code objects (verified by decoding the regenerated code), and everything else is kept as separate cropped images.
/// </summary>
public sealed class DesignReconstructor
{
    private static readonly Dictionary<string, BarcodeSymbology> Symbologies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["QR_CODE"] = BarcodeSymbology.Qr, ["CODE_128"] = BarcodeSymbology.Code128, ["CODE_39"] = BarcodeSymbology.Code39,
        ["EAN_13"] = BarcodeSymbology.Ean13, ["EAN_8"] = BarcodeSymbology.Ean8, ["UPC_A"] = BarcodeSymbology.UpcA,
        ["UPC_E"] = BarcodeSymbology.UpcE, ["ITF"] = BarcodeSymbology.Itf, ["DATA_MATRIX"] = BarcodeSymbology.DataMatrix,
        ["PDF_417"] = BarcodeSymbology.Pdf417, ["AZTEC"] = BarcodeSymbology.Aztec
    };

    private readonly IBarcodeService _barcodes;

    public DesignReconstructor(IBarcodeService barcodes) => _barcodes = barcodes;

    public ReconstructionOutcome Build(AnalysisResult analysis, RawImage original, ReconstructionOptions options)
    {
        ImageOps.Validate(original);
        var warnings = new List<string>(analysis.Warnings);
        var corrections = new List<string>();

        var dpi = options.Dpi > 0 ? options.Dpi : 300;
        var mmPerPx = LengthUnits.MmPerInch / dpi;
        var longest = Math.Max(original.Width, original.Height);
        var shortest = Math.Min(original.Width, original.Height);
        if (longest * mmPerPx > CardSize.MaxMm)
        {
            mmPerPx = CardSize.MaxMm / longest;
            warnings.Add($"The image is larger than {CardSize.MaxMm:0} mm at {dpi:0} dpi, so the card was scaled down to fit.");
        }
        if (shortest * mmPerPx < CardSize.MinMm)
        {
            mmPerPx = CardSize.MinMm / shortest;
            warnings.Add($"The image is smaller than {CardSize.MinMm:0} mm at {dpi:0} dpi, so the card was scaled up to the minimum size.");
        }
        var size = new CardSize(Math.Round(original.Width * mmPerPx, 2), Math.Round(original.Height * mmPerPx, 2));
        if (!size.IsValid) throw new ReconstructionException("The image proportions cannot be used as a card size.");

        var detected = analysis.Elements;
        if (detected.Count > options.MaxObjects)
        {
            warnings.Add($"{detected.Count} elements were found; only the {options.MaxObjects} largest were kept.");
            detected = detected.OrderByDescending(e => (long)e.Width * e.Height).Take(options.MaxObjects).ToList();
        }

        Directory.CreateDirectory(options.AssetDirectory);
        var imageCounter = 0;
        var built = new List<(int Order, long Area, DesignElement Element)>();

        foreach (var e in detected)
        {
            var element = ConvertOne(e, original, mmPerPx, options, ref imageCounter, corrections, out var order);
            if (element is not null) built.Add((order, (long)e.Width * e.Height, element));
        }

        var ordered = built.OrderBy(b => b.Order).ThenByDescending(b => b.Area).Select(b => b.Element).ToImmutableList();
        var background = ColorHex.IsValid(analysis.BackgroundHex) ? analysis.BackgroundHex : "#FFFFFF";
        var design = new CardDesign { Size = size, Front = new DesignSurface { Elements = ordered, BackgroundColorHex = background } };

        var text = ordered.OfType<TextElement>().Count();
        var shapes = ordered.OfType<ShapeElement>().Count();
        var codes = ordered.OfType<BarcodeElement>().Count();
        var images = ordered.OfType<ImageElement>().Count();
        var uncertain = ordered.Count(e => e.Source is { } s && (s.NeedsReview || s.Confidence < 0.6));
        var report = new ReconstructionReport(detected.Count, text, shapes, images, codes, uncertain, corrections, warnings, analysis.ModeUsed);
        return new ReconstructionOutcome(design, report);
    }

    private DesignElement? ConvertOne(DetectedElement e, RawImage original, double mmPerPx, ReconstructionOptions options, ref int imageCounter, List<string> corrections, out int order)
    {
        double X(int px) => Math.Round(px * mmPerPx, 3);
        var source = new ReconstructionInfo
        {
            Method = e.Method, Confidence = Math.Round(e.Confidence, 2), SourceX = e.X, SourceY = e.Y, SourceWidth = e.Width, SourceHeight = e.Height,
            NeedsReview = e.NeedsReview, Note = e.Note
        };

        switch (e.Kind)
        {
            case DetectedKind.Rectangle:
            case DetectedKind.Ellipse:
            {
                var stroke = e.StrokeWidthPx * mmPerPx;
                var outline = e.FillHex is null && stroke > 0;
                var inset = outline ? stroke / 2 : 0;
                order = outline ? 1 : 0;
                return new ShapeElement
                {
                    Name = e.Kind == DetectedKind.Rectangle ? (outline ? "Border" : "Rectangle") : (Math.Abs(e.Width - e.Height) <= 0.08 * Math.Max(e.Width, e.Height) ? "Circle" : "Ellipse"),
                    Shape = e.Kind == DetectedKind.Rectangle ? ShapeKind.Rectangle : ShapeKind.Ellipse,
                    X = X(e.X) + inset, Y = X(e.Y) + inset,
                    Width = Math.Max(0.1, X(e.Width) - 2 * inset), Height = Math.Max(0.1, X(e.Height) - 2 * inset),
                    FillColorHex = e.FillHex, StrokeColorHex = e.StrokeHex ?? e.ColorHex ?? "#000000", StrokeWidthMm = outline ? Math.Round(stroke, 3) : 0,
                    Source = source
                };
            }

            case DetectedKind.Line:
            {
                order = 5;
                var horizontal = e.Width >= e.Height;
                var length = X(horizontal ? e.Width : e.Height);
                var thickness = Math.Max(0.1, X(horizontal ? e.Height : e.Width));
                var cx = X(e.X) + X(e.Width) / 2; var cy = X(e.Y) + X(e.Height) / 2;
                return new ShapeElement
                {
                    Name = "Line", Shape = ShapeKind.Line,
                    X = cx - length / 2, Y = cy - thickness / 2, Width = length, Height = thickness,
                    RotationDeg = horizontal ? 0 : 90,
                    StrokeColorHex = e.StrokeHex ?? e.ColorHex ?? "#000000", StrokeWidthMm = Math.Round(thickness, 3),
                    Source = source
                };
            }

            case DetectedKind.Text:
            {
                order = 7;
                var text = e.Text ?? string.Empty;
                var lines = Math.Max(1, text.Split('\n').Length);
                var lineMm = X(e.Height) / lines;
                var pt = e.FontSizePx > 0 ? e.FontSizePx * mmPerPx * 72 / LengthUnits.MmPerInch : lineMm * 72 / LengthUnits.MmPerInch * 0.85;
                return new TextElement
                {
                    Name = "Text: " + (text.Length > 24 ? text[..24] : text).Replace('\n', ' '),
                    Text = text, X = X(e.X), Y = X(e.Y), Width = X(e.Width) * (lines > 1 ? 1.06 : 1.0), Height = X(e.Height),
                    FontSizePt = Math.Round(Math.Clamp(pt, 4, 200), 1), Bold = e.Bold, Italic = e.Italic,
                    ColorHex = ColorHex.IsValid(e.ColorHex) ? e.ColorHex! : "#000000",
                    HorizontalAlign = e.Alignment switch { "center" => HorizontalAlign.Center, "right" => HorizontalAlign.Right, _ => HorizontalAlign.Left },
                    VerticalAlign = VerticalAlign.Middle, Multiline = lines > 1, Wrap = lines > 1,
                    RotationDeg = e.RotationDeg, Source = source
                };
            }

            case DetectedKind.Code:
            {
                if (TryNativeCode(e, out var symbology, out var data))
                {
                    order = 6;
                    return new BarcodeElement
                    {
                        Name = symbology == BarcodeSymbology.Qr ? "QR code" : "Barcode " + symbology,
                        Symbology = symbology, Content = data, ShowText = false,
                        X = X(e.X), Y = X(e.Y), Width = X(e.Width), Height = X(e.Height), Source = source
                    };
                }
                corrections.Add($"The code at ({e.X}, {e.Y}) was decoded as {e.CodeFormat} but could not be recreated and verified. It was kept as an image; re-create it manually.");
                return CropImage(e with { NeedsReview = true, Confidence = Math.Min(e.Confidence, 0.4), Note = "Decoded code could not be recreated; kept as an image." },
                                 original, mmPerPx, options, ref imageCounter, "Code image", 4, out order);
            }

            case DetectedKind.TextRegion:
                corrections.Add($"Text at ({e.X}, {e.Y}) was located but not read. It is an image; retype it as text.");
                return CropImage(e, original, mmPerPx, options, ref imageCounter, "Unread text", 3, out order);

            case DetectedKind.Photo:
                return CropImage(e, original, mmPerPx, options, ref imageCounter, "Photo", 2, out order);

            default:
                if (e.NeedsReview) corrections.Add($"Graphic at ({e.X}, {e.Y}): {e.Note}");
                return CropImage(e, original, mmPerPx, options, ref imageCounter, "Graphic", 3, out order);
        }
    }

    private bool TryNativeCode(DetectedElement e, out BarcodeSymbology symbology, out string data)
    {
        symbology = BarcodeSymbology.Qr; data = e.CodeData ?? string.Empty;
        if (string.IsNullOrEmpty(data) || e.CodeFormat is null || !Symbologies.TryGetValue(e.CodeFormat, out symbology)) return false;
        try
        {
            var size = symbology is BarcodeSymbology.Qr or BarcodeSymbology.DataMatrix or BarcodeSymbology.Aztec ? (400, 400) : (600, 240);
            var image = _barcodes.Generate(new BarcodeRequest(data, symbology, size.Item1, size.Item2));
            var again = _barcodes.Decode(image);
            return again is not null && again.Text == data;
        }
        catch (Exception ex) when (ex is BarcodeException or ArgumentException)
        {
            return false;
        }
    }

    private static ImageElement CropImage(DetectedElement e, RawImage original, double mmPerPx, ReconstructionOptions options, ref int counter, string label, int order, out int orderOut)
    {
        orderOut = order;
        var crop = ImageOps.Crop(original, e.X, e.Y, e.Width, e.Height);
        counter++;
        var path = Path.Combine(options.AssetDirectory, $"region-{counter:000}.png");
        File.WriteAllBytes(path, ImageOps.ToPng(crop));
        return new ImageElement
        {
            Name = $"{label} {counter}", AssetPath = path, Fit = ImageFit.Stretch,
            X = Math.Round(e.X * mmPerPx, 3), Y = Math.Round(e.Y * mmPerPx, 3),
            Width = Math.Max(0.1, Math.Round(e.Width * mmPerPx, 3)), Height = Math.Max(0.1, Math.Round(e.Height * mmPerPx, 3)),
            Source = new ReconstructionInfo
            {
                Method = e.Method == "barcode-decoded" ? "image-crop" : e.Method, Confidence = Math.Round(e.Confidence, 2),
                SourceX = e.X, SourceY = e.Y, SourceWidth = e.Width, SourceHeight = e.Height, NeedsReview = e.NeedsReview, Note = e.Note
            }
        };
    }
}
