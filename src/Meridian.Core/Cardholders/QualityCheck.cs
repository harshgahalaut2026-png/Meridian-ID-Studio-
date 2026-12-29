using System.Collections.Immutable;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Imaging;
using Meridian.Core.Records;
using Meridian.Core.Rendering;

namespace Meridian.Core.Cardholders;

public enum QualitySeverity { Error, Warning }

public sealed record QualityIssue(QualitySeverity Severity, string Message, CardSide? Side = null, Guid? ElementId = null)
{
    public override string ToString() => $"{Severity}: {(Side is null ? string.Empty : Side + " - ")}{Message}";
}

/// <summary>
/// Checks one cardholder on one design before export or printing. It only reports: neither the design nor the record
/// is changed. Errors would give a wrong or unreadable card; warnings are worth a look.
/// </summary>
public static class QualityCheck
{
    public const int MinImageDpi = 150;

    /// <param name="textOverflows">Measures with real fonts; supplied by the desktop app. Null skips the text check.</param>
    public static IReadOnlyList<QualityIssue> Run(
        CardDesign design, IReadOnlyList<CardholderField> fields, Cardholder record, string photoFolder,
        Func<TextElement, bool>? textOverflows = null, IBarcodeService? barcodes = null,
        Func<string, string?>? imageProblem = null, int outputDpi = 300)
    {
        var issues = new List<QualityIssue>();
        void Error(string m, CardSide? side = null, Guid? id = null) => issues.Add(new QualityIssue(QualitySeverity.Error, m, side, id));
        void Warn(string m, CardSide? side = null, Guid? id = null) => issues.Add(new QualityIssue(QualitySeverity.Warning, m, side, id));

        foreach (var error in CardholderValidator.Validate(fields, record)) Error(error.Message);

        // the same size rules the renderer enforces
        try { CardRenderMath.Validate(design.Size, outputDpi); }
        catch (CardRenderException ex) { Error(ex.Message); }
        foreach (var problem in PlaceholderCheck.FindProblems(design)) Warn(problem);

        // hidden objects are not printed, so their bindings do not matter
        DesignSurface Visible(DesignSurface s) => s with { Elements = s.Elements.Where(e => e.Visible).ToImmutableList() };
        var visible = design with { Front = Visible(design.Front), Back = Visible(design.Back) };
        var card = CardholderBinding.Bind(visible, fields, record, photoFolder);

        foreach (var issue in card.Issues)
        {
            if (issue.Kind == BindingIssueKind.MissingColumn) Error($"The design uses '{issue.Field}', but there is no cardholder field with that name.");
            else if (issue.Kind == BindingIssueKind.EmptyValue) Warn($"'{issue.Field}' is used by the design but is empty.");
            else Error(issue.Message);
        }

        var used = DesignFields.Collect(visible).Select(f => Normalise(f.Name)).ToHashSet();
        foreach (var field in fields.Where(f => f.Required && !used.Contains(Normalise(f.Name))))
            Warn($"Required field '{field.Name}' does not appear anywhere on the card.");

        if (visible.Front.Elements.Count == 0) Error("The front of the card has nothing on it.", CardSide.Front);
        if (design.Back.Elements.Count > 0 && visible.Back.Elements.Count == 0) Warn("Every object on the back is hidden.", CardSide.Back);

        foreach (var side in new[] { CardSide.Front, CardSide.Back })
        {
            var outside = DesignAnalysis.FindOutsideCard(card.Design, side).ToHashSet();
            foreach (var element in card.Design.GetSurface(side).Elements)
            {
                var label = string.IsNullOrWhiteSpace(element.Name) ? element.Kind : element.Name;
                if (outside.Contains(element.Id))
                {
                    // clipped text or codes lose information; backgrounds and shapes often bleed over the edge on purpose
                    var message = $"{label} extends beyond the card edge and will be clipped.";
                    if (element is TextElement or BarcodeElement) Error(message, side, element.Id);
                    else Warn(message, side, element.Id);
                }

                switch (element)
                {
                    case TextElement t:
                        if (t.Text.Length > 0 && textOverflows?.Invoke(t) == true) Error($"{label}: the text does not fit and will be cut off.", side, t.Id);
                        break;
                    case BarcodeElement b:
                        if (BarcodeColors.ContrastProblem(b.ForegroundHex, b.BackgroundHex) is { } contrast) Error($"{label}: {contrast}", side, b.Id);
                        if (BarcodeValidator.Validate(b.Symbology, b.Content) is { } problem)
                        {
                            // a bound value that failed was already reported by the binder
                            if (string.IsNullOrWhiteSpace(b.BoundField) || b.Content.Length == 0) Error($"{label}: {problem}", side, b.Id);
                        }
                        else if (barcodes is not null && BarcodeColors.ContrastProblem(b.ForegroundHex, b.BackgroundHex) is null)
                        {
                            // some values pass the rules but still cannot be encoded (for example too long for a QR code)
                            try
                            {
                                var perMm = CardRenderMath.PixelsPerMm(outputDpi);
                                barcodes.Generate(new BarcodeRequest(b.Content, b.Symbology,
                                    Math.Clamp((int)Math.Round(b.Width * perMm), 16, 4096), Math.Clamp((int)Math.Round(b.Height * perMm), 16, 4096), 4, b.ErrorCorrection));
                            }
                            catch (BarcodeException ex) { Error($"{label}: {ex.Message}", side, b.Id); }
                        }
                        break;
                    case ImageElement i:
                        CheckImage(i, label, side);
                        break;
                }
            }
        }
        return issues.Distinct().ToList();

        void CheckImage(ImageElement image, string label, CardSide side)
        {
            if (string.IsNullOrWhiteSpace(image.AssetPath))
            {
                // export refuses a bound picture that has no file; an unbound empty box just prints nothing
                if (!string.IsNullOrWhiteSpace(image.BoundField)) Error($"{label}: there is no picture for '{image.BoundField}'.", side, image.Id);
                else Warn($"{label} has no picture.", side, image.Id);
                return;
            }
            if (!File.Exists(image.AssetPath))
            {
                Error($"{label}: the picture file is missing.", side, image.Id);
                return;
            }
            if (imageProblem?.Invoke(image.AssetPath) is { } unreadable)
            {
                Error($"{label}: the picture cannot be used ({unreadable}).", side, image.Id);
                return;
            }
            var extension = Path.GetExtension(image.AssetPath).ToLowerInvariant();
            if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif")) return;   // size cannot be read from the header
            (int Width, int Height)? size;
            try { size = ImageSizeReader.TryReadOriented(File.ReadAllBytes(image.AssetPath)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Error($"{label}: the picture cannot be read ({ex.Message}).", side, image.Id);
                return;
            }
            if (size is not { } px) { Error($"{label}: the picture is damaged or not a supported image.", side, image.Id); return; }
            if (ImageLimits.Problem(px.Width, px.Height) is { } tooLarge) { Error($"{label}: {tooLarge}.", side, image.Id); return; }
            if (EffectiveDpi(image, px.Width, px.Height) is { } dpi && dpi < MinImageDpi)
                Warn($"{label}: about {dpi:0} dpi at this size; it may look blurred (aim for {MinImageDpi} or more).", side, image.Id);
        }
    }

    /// <summary>Source pixels per printed inch after cropping and fitting; null when it depends on the file's own dpi.</summary>
    public static double? EffectiveDpi(ImageElement image, int pixelWidth, int pixelHeight)
    {
        if (image.Fit == ImageFit.None || image.Width <= 0 || image.Height <= 0) return null;
        var w = pixelWidth * Math.Max(0.01, 1 - image.CropLeft - image.CropRight);
        var h = pixelHeight * Math.Max(0.01, 1 - image.CropTop - image.CropBottom);
        double mmPerPixel = image.Fit switch
        {
            ImageFit.Fit => Math.Min(image.Width / w, image.Height / h),
            _ => Math.Max(image.Width / w, image.Height / h)   // Fill, and the worse axis of Stretch
        };
        return 25.4 / mmPerPixel;
    }

    private static string Normalise(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
