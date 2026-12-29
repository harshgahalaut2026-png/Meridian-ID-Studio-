using System.Globalization;
using System.Net;
using System.Text;
using System.Xml;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Imaging;

namespace Meridian.Core.Rendering;

public sealed record SvgResult(string Svg, IReadOnlyList<string> Warnings);

/// <summary>
/// Writes one side of a card as a vector SVG (1 user unit = 1 mm, so the file opens at the real card size). Shapes, text and
/// barcodes are true vectors; images are embedded. Known differences from the PNG/PDF output are returned as warnings:
/// text is wrapped with an estimate (fonts are not measured) and justified text is left-aligned.
/// </summary>
public static class SvgCardWriter
{
    private const double LineHeight = 1.2;
    private const double AvgCharWidthEm = 0.55;

    public static SvgResult Write(CardDesign design, CardSide side, IBarcodeService barcodes, bool strict, bool transparentBackground = false)
    {
        if (!design.Size.IsValid) throw new CardRenderException($"The card size {design.Size.WidthMm} x {design.Size.HeightMm} mm is not supported.");
        var surface = design.GetSurface(side);
        var warnings = new List<string>();
        var w = design.Size.WidthMm; var h = design.Size.HeightMm;
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{N(w)}mm\" height=\"{N(h)}mm\" viewBox=\"0 0 {N(w)} {N(h)}\">\n");
        sb.Append($"<defs><clipPath id=\"card\"><rect x=\"0\" y=\"0\" width=\"{N(w)}\" height=\"{N(h)}\"/></clipPath></defs>\n");
        if (!transparentBackground)
        {
            var bgPaint = Paint(surface.BackgroundColorHex, "#FFFFFF");
            var bgAlpha = Alpha("fill", surface.BackgroundColorHex);
            sb.Append($"<rect x=\"0\" y=\"0\" width=\"{N(w)}\" height=\"{N(h)}\" fill=\"{bgPaint}\"{bgAlpha}/>\n");
        }
        sb.Append("<g clip-path=\"url(#card)\">\n");

        var clipId = 0;
        foreach (var el in surface.Elements)
        {
            if (!el.Visible) continue;
            var cx = el.X + el.Width / 2; var cy = el.Y + el.Height / 2;
            var attrs = new StringBuilder();
            if (Math.Abs(el.RotationDeg) > 0.001) attrs.Append($" transform=\"rotate({N(el.RotationDeg)} {N(cx)} {N(cy)})\"");
            if (el.Opacity < 0.999) attrs.Append($" opacity=\"{N(Math.Clamp(el.Opacity, 0, 1))}\"");
            sb.Append($"<g{attrs}>\n");
            switch (el)
            {
                case ShapeElement s: Shape(sb, s); break;
                case TextElement t: Text(sb, t, ref clipId, warnings); break;
                case ImageElement i: Image(sb, i, strict, warnings, ref clipId); break;
                case BarcodeElement b: WriteBarcode(sb, b, barcodes, strict, warnings); break;
            }
            sb.Append("</g>\n");
        }
        sb.Append("</g>\n</svg>\n");
        return new SvgResult(sb.ToString(), warnings.Distinct().ToList());
    }

    // ---------- elements ----------

    private static void Shape(StringBuilder sb, ShapeElement s)
    {
        var fill = string.IsNullOrWhiteSpace(s.FillColorHex) ? "none" : Paint(s.FillColorHex, "none");
        var fillAlpha = string.IsNullOrWhiteSpace(s.FillColorHex) ? string.Empty : Alpha("fill", s.FillColorHex);
        var stroke = s.StrokeWidthMm > 0 ? $" stroke=\"{Paint(s.StrokeColorHex, "#000000")}\" stroke-width=\"{N(s.StrokeWidthMm)}\"{Alpha("stroke", s.StrokeColorHex)}" : string.Empty;
        switch (s.Shape)
        {
            case ShapeKind.Rectangle:
                sb.Append($"<rect x=\"{N(s.X)}\" y=\"{N(s.Y)}\" width=\"{N(s.Width)}\" height=\"{N(s.Height)}\" rx=\"{N(Math.Max(0, s.CornerRadiusMm))}\" fill=\"{fill}\"{fillAlpha}{stroke}/>\n");
                break;
            case ShapeKind.Ellipse:
                sb.Append($"<ellipse cx=\"{N(s.X + s.Width / 2)}\" cy=\"{N(s.Y + s.Height / 2)}\" rx=\"{N(s.Width / 2)}\" ry=\"{N(s.Height / 2)}\" fill=\"{fill}\"{fillAlpha}{stroke}/>\n");
                break;
            default:
                if (s.StrokeWidthMm > 0)
                    sb.Append($"<line x1=\"{N(s.X)}\" y1=\"{N(s.Y + s.Height / 2)}\" x2=\"{N(s.X + s.Width)}\" y2=\"{N(s.Y + s.Height / 2)}\"{stroke}/>\n");
                break;
        }
    }

    private static void Text(StringBuilder sb, TextElement t, ref int clipId, List<string> warnings)
    {
        var source = t.Text ?? string.Empty;
        if (!t.Multiline) source = source.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        var parsed = t.RichText ? RichTextMarkup.Parse(source) : new RichTextResult(source, Array.Empty<RichSpan>());
        var raw = parsed.PlainText;
        // The box is drawn even when the text is empty, matching the PNG output.
        var fill = string.IsNullOrWhiteSpace(t.BoxFillHex) ? null : t.BoxFillHex;
        var border = string.IsNullOrWhiteSpace(t.BoxBorderHex) || t.BoxBorderWidthMm <= 0 ? null : t.BoxBorderHex;
        if (fill is not null || border is not null)
        {
            sb.Append($"<rect x=\"{N(t.X)}\" y=\"{N(t.Y)}\" width=\"{N(t.Width)}\" height=\"{N(t.Height)}\" rx=\"{N(Math.Max(0, t.BoxCornerRadiusMm))}\"");
            sb.Append(fill is null ? " fill=\"none\"" : $" fill=\"{Paint(fill, "#FFFFFF")}\"{Alpha("fill", fill)}");
            if (border is not null) sb.Append($" stroke=\"{Paint(border, "#000000")}\"{Alpha("stroke", border)} stroke-width=\"{N(t.BoxBorderWidthMm)}\"");
            sb.Append("/>\n");
        }
        if (raw.Length == 0) return;
        if (t.AutoSize) warnings.Add("Shrink-to-fit in SVG is estimated; its size can differ from PNG/PDF.");

        var baseEm = t.FontSizePt * CardRenderMath.MmPerInch / 72.0;
        var scale = t.AutoSize ? TextFit.Scale(t.FontSizePt, s => EstimateFits(t, s)) : 1;
        var emMm = baseEm * scale;
        double SpanEm(RichSpan? s) => s?.SizePt is { } pt ? pt * CardRenderMath.MmPerInch / 72.0 * scale : emMm;

        var spacing = SpacingMm(t) * scale;
        if (spacing != 0 && SpacedTextLayout.NeedsShaping(raw))
        {
            spacing = 0;
            warnings.Add($"Letter spacing is not applied to '{t.Name}' because its script joins or reorders letters.");
        }
        var wrap = t.Wrap && t.Multiline;
        IReadOnlyList<LayoutLine> lines = SpacedTextLayout.Layout(raw, parsed.Spans, t.Width, wrap, spacing,
            (_, span) => SpanEm(span) * AvgCharWidthEm);
        if (!wrap) lines = lines.Take(1).ToList();

        if (!EstimateFits(t, scale)) warnings.Add($"Text '{t.Name}' may not fit its box.");
        if (wrap) warnings.Add("Text wrapping in SVG is estimated because fonts are not measured; line breaks can differ from PNG/PDF.");
        if (t.HorizontalAlign == HorizontalAlign.Justify) warnings.Add("Justified text is left-aligned in SVG.");

        var factor = LineHeight * Math.Clamp(t.LineSpacing, 0.5, 3);
        var heights = lines.Select(l => (l.Glyphs.Count == 0 ? emMm : l.Glyphs.Max(g => SpanEm(g.Span))) * factor).ToList();
        var blockH = heights.Sum();
        var top = t.VerticalAlign switch
        {
            VerticalAlign.Top => t.Y,
            VerticalAlign.Middle => t.Y + (t.Height - blockH) / 2,
            _ => t.Y + t.Height - blockH
        };
        var (anchor, x) = t.HorizontalAlign switch
        {
            HorizontalAlign.Center => ("middle", t.X + t.Width / 2),
            HorizontalAlign.Right => ("end", t.X + t.Width),
            _ => ("start", t.X)
        };

        var id = "t" + (++clipId);
        sb.Append($"<clipPath id=\"{id}\"><rect x=\"{N(t.X)}\" y=\"{N(t.Y)}\" width=\"{N(t.Width)}\" height=\"{N(t.Height)}\"/></clipPath>\n");
        sb.Append($"<g clip-path=\"url(#{id})\"><text font-family=\"{Esc(t.FontFamily)}\" font-size=\"{N(emMm)}\" letter-spacing=\"{N(spacing)}\" fill=\"{Paint(t.ColorHex, "#000000")}\"{Alpha("fill", t.ColorHex)}")
          .Append(t.Bold ? " font-weight=\"bold\"" : string.Empty)
          .Append(t.Italic ? " font-style=\"italic\"" : string.Empty)
          .Append(t.Underline ? " text-decoration=\"underline\"" : string.Empty)
          .Append($" text-anchor=\"{anchor}\" xml:space=\"preserve\">");
        var y = top;
        for (var i = 0; i < lines.Count; i++)
        {
            var lineEm = heights[i] / factor;
            sb.Append($"<tspan x=\"{N(x)}\" y=\"{N(y + lineEm * 0.95)}\">");
            AppendRuns(sb, lines[i], SpanEm);
            sb.Append("</tspan>");
            y += heights[i];
        }
        sb.Append("</text></g>\n");
    }

    private static void AppendRuns(StringBuilder sb, LayoutLine line, Func<RichSpan?, double> em)
    {
        var i = 0;
        while (i < line.Glyphs.Count)
        {
            var span = line.Glyphs[i].Span;
            var run = new StringBuilder();
            while (i < line.Glyphs.Count && Equals(line.Glyphs[i].Span, span)) run.Append(line.Glyphs[i++].Text);
            var style = new StringBuilder();
            if (span is not null)
            {
                if (span.Bold) style.Append(" font-weight=\"bold\"");
                if (span.Italic) style.Append(" font-style=\"italic\"");
                if (span.Underline) style.Append(" text-decoration=\"underline\"");
                if (span.ColorHex is not null) style.Append($" fill=\"{Paint(span.ColorHex, "#000000")}\"{Alpha("fill", span.ColorHex)}");
                if (span.SizePt is not null) style.Append($" font-size=\"{N(em(span))}\"");
            }
            if (style.Length == 0) sb.Append(Esc(run.ToString()));
            else sb.Append($"<tspan{style}>{Esc(run.ToString())}</tspan>");
        }
    }

    private static double SpacingMm(TextElement t) => Math.Clamp(t.LetterSpacingPt, -2, 20) * CardRenderMath.MmPerInch / 72.0;

    private static List<string> Lines(TextElement t, string raw, double emMm)
    {
        var paragraphs = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (!t.Multiline) return new List<string> { string.Join(' ', paragraphs) };
        if (!t.Wrap) return new List<string> { paragraphs[0] };
        return paragraphs.SelectMany(p => Wrap(p, t.Width, emMm * AvgCharWidthEm + SpacingMm(t))).ToList();
    }

    /// <summary>Estimates from an average character width whether the text fits its box; fonts are not measured.</summary>
    public static bool EstimateFits(TextElement t, double scale = 1)
    {
        var raw = t.RichText ? RichTextMarkup.Strip(t.Text) : t.Text ?? string.Empty;
        if (raw.Length == 0) return true;
        var emMm = t.FontSizePt * CardRenderMath.MmPerInch / 72.0 * scale;
        var lines = Lines(t, raw, emMm);
        return lines.Max(l => l.Length * emMm * AvgCharWidthEm + Math.Max(0, l.Length - 1) * SpacingMm(t) * scale) <= t.Width
               && lines.Count * emMm * LineHeight * Math.Clamp(t.LineSpacing, 0.5, 3) <= t.Height;
    }

    internal static IEnumerable<string> Wrap(string paragraph, double widthMm, double charMm)
    {
        var perLine = Math.Max(1, (int)Math.Floor(widthMm / Math.Max(0.01, charMm)));
        if (paragraph.Length <= perLine) { yield return paragraph; yield break; }
        var current = new StringBuilder();
        foreach (var word in paragraph.Split(' '))
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > perLine) { yield return current.ToString(); current.Clear(); }
            if (current.Length > 0) current.Append(' ');
            current.Append(word);
        }
        yield return current.ToString();
    }

    private static void Image(StringBuilder sb, ImageElement img, bool strict, List<string> warnings, ref int clipId)
    {
        if (string.IsNullOrWhiteSpace(img.AssetPath))
        {
            if (strict && !string.IsNullOrWhiteSpace(img.BoundField))
                throw new CardRenderException($"Image '{Label(img)}': this record has no image for field '{img.BoundField}'.");
            return;
        }
        byte[] data;
        try
        {
            if (!File.Exists(img.AssetPath)) throw new FileNotFoundException("the file was not found");
            data = File.ReadAllBytes(img.AssetPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (strict) throw new CardRenderException($"Image '{Label(img)}' could not be loaded ({Path.GetFileName(img.AssetPath)}): {ex.Message}", ex);
            warnings.Add($"Image '{Label(img)}' is missing and was left out.");
            return;
        }
        var mime = Path.GetExtension(img.AssetPath).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".bmp" => "image/bmp",
            ".svg" => "image/svg+xml", ".webp" => "image/webp", _ => null
        };
        if (mime is null)
        {
            if (strict) throw new CardRenderException($"Image '{Label(img)}': the file type of {Path.GetFileName(img.AssetPath)} cannot be embedded in SVG.");
            warnings.Add($"Image '{Label(img)}' has a file type that cannot be embedded in SVG and was left out.");
            return;
        }
        if (img.Fit == ImageFit.None) warnings.Add("Image fit 'None' (original size) is exported as 'Fit' in SVG.");

        if (ExifOrientation.Read(data) != 1)
            warnings.Add($"Image '{Label(img)}' carries camera rotation. SVG viewers may not all apply it; PNG and PDF export do.");

        var par = img.Fit switch { ImageFit.Fill => "xMidYMid slice", ImageFit.Stretch => "none", _ => "xMidYMid meet" };
        var id = "i" + (++clipId);
        sb.Append($"<clipPath id=\"{id}\"><rect x=\"{N(img.X)}\" y=\"{N(img.Y)}\" width=\"{N(img.Width)}\" height=\"{N(img.Height)}\"/></clipPath>\n");
        var href = $"data:{mime};base64,{Convert.ToBase64String(data)}";
        var cropped = img.CropLeft > 0 || img.CropTop > 0 || img.CropRight > 0 || img.CropBottom > 0;
        if (cropped && ImageSizeReader.TryReadOriented(data) is { } size)
        {
            // Same pixel rectangle as the PNG/PDF renderer.
            var px = (int)(size.Width * Math.Clamp(img.CropLeft, 0, 0.95));
            var py = (int)(size.Height * Math.Clamp(img.CropTop, 0, 0.95));
            var pw = Math.Min(size.Width - px, Math.Max(1, size.Width - px - (int)(size.Width * Math.Clamp(img.CropRight, 0, 0.95))));
            var ph = Math.Min(size.Height - py, Math.Max(1, size.Height - py - (int)(size.Height * Math.Clamp(img.CropBottom, 0, 0.95))));
            sb.Append($"<svg clip-path=\"url(#{id})\" x=\"{N(img.X)}\" y=\"{N(img.Y)}\" width=\"{N(img.Width)}\" height=\"{N(img.Height)}\" viewBox=\"{px} {py} {pw} {ph}\" preserveAspectRatio=\"{par}\">");
            // The outer clip uses card units; this one hides the cropped-away pixels when the picture is letterboxed.
            sb.Append($"<clipPath id=\"{id}c\"><rect x=\"{px}\" y=\"{py}\" width=\"{pw}\" height=\"{ph}\"/></clipPath>");
            sb.Append($"<image clip-path=\"url(#{id}c)\" width=\"{size.Width}\" height=\"{size.Height}\" preserveAspectRatio=\"none\" href=\"{href}\"/></svg>\n");
        }
        else
        {
            if (cropped) warnings.Add("Image crop could not be applied in SVG for this file type; the whole image is shown.");
            sb.Append($"<image clip-path=\"url(#{id})\" x=\"{N(img.X)}\" y=\"{N(img.Y)}\" width=\"{N(img.Width)}\" height=\"{N(img.Height)}\" preserveAspectRatio=\"{par}\" href=\"{href}\"/>\n");
        }
        if (img.BorderWidthMm > 0 && !string.IsNullOrWhiteSpace(img.BorderColorHex))
            sb.Append($"<rect x=\"{N(img.X)}\" y=\"{N(img.Y)}\" width=\"{N(img.Width)}\" height=\"{N(img.Height)}\" fill=\"none\" stroke=\"{Paint(img.BorderColorHex, "#000000")}\"{Alpha("stroke", img.BorderColorHex)} stroke-width=\"{N(img.BorderWidthMm)}\"/>\n");
    }

    private static void WriteBarcode(StringBuilder sb, BarcodeElement b, IBarcodeService barcodes, bool strict, List<string> warnings)
    {
        var problem = BarcodeValidator.Validate(b.Symbology, b.Content);
        // Strict output refuses unreadable colours, as PNG/PDF export does.
        if (strict) problem ??= BarcodeColors.ContrastProblem(b.ForegroundHex, b.BackgroundHex);
        if (problem is not null)
        {
            if (strict) throw new CardRenderException($"Barcode '{Label(b)}' ({b.Symbology}): {problem}");
            warnings.Add($"Barcode '{Label(b)}' was left out: {problem}");
            return;
        }
        var square = b.Symbology is BarcodeSymbology.Qr or BarcodeSymbology.DataMatrix or BarcodeSymbology.Aztec;
        var showText = b.ShowText && !square && b.Symbology != BarcodeSymbology.Pdf417;
        var textH = showText ? b.Height * 0.2 : 0;
        var areaH = Math.Max(0.5, b.Height - textH);
        var side = Math.Min(b.Width, areaH);
        var (dx, dy, dw, dh) = square ? (b.X + (b.Width - side) / 2, b.Y + (areaH - side) / 2, side, side) : (b.X, b.Y, b.Width, areaH);

        // Generate at ~20 px/mm (capped) and convert the dark pixels to merged vector rectangles.
        var wPx = Math.Clamp((int)Math.Round(dw * 20), 32, 2048);
        var hPx = Math.Clamp((int)Math.Round(dh * 20), 32, 2048);
        RawImage image;
        try { image = barcodes.Generate(new BarcodeRequest(b.Content, b.Symbology, wPx, hPx, 4, b.ErrorCorrection)); }
        catch (BarcodeException ex)
        {
            if (strict) throw new CardRenderException($"Barcode '{Label(b)}' ({b.Symbology}): {ex.Message}", ex);
            return;
        }

        if (!string.IsNullOrWhiteSpace(b.BackgroundHex))
            sb.Append($"<rect x=\"{N(dx)}\" y=\"{N(dy)}\" width=\"{N(dw)}\" height=\"{N(dh)}\" fill=\"{Paint(b.BackgroundHex, "#FFFFFF")}\"{Alpha("fill", b.BackgroundHex)}/>\n");
        var fill = Paint(b.ForegroundHex, "#000000");
        var sx = dw / image.Width; var sy = dh / image.Height;
        sb.Append($"<g fill=\"{fill}\"{Alpha("fill", b.ForegroundHex)} shape-rendering=\"crispEdges\">");
        var open = new Dictionary<(int Start, int End), int>();   // run -> row where it began
        for (var y = 0; y <= image.Height; y++)
        {
            var runs = y < image.Height ? Runs(image, y) : new List<(int, int)>();
            var current = new HashSet<(int, int)>(runs);
            foreach (var key in open.Keys.ToList())
            {
                if (current.Contains(key)) continue;
                var startRow = open[key];
                sb.Append($"<rect x=\"{N(dx + key.Start * sx)}\" y=\"{N(dy + startRow * sy)}\" width=\"{N((key.End - key.Start) * sx)}\" height=\"{N((y - startRow) * sy)}\"/>");
                open.Remove(key);
            }
            foreach (var run in runs) if (!open.ContainsKey(run)) open[run] = y;
        }
        sb.Append("</g>\n");

        if (showText && textH > 0.8)
            sb.Append($"<text x=\"{N(b.X + b.Width / 2)}\" y=\"{N(b.Y + b.Height - textH * 0.2)}\" font-family=\"Consolas, monospace\" font-size=\"{N(textH * 0.8)}\" text-anchor=\"middle\" fill=\"{fill}\">{Esc(b.Content)}</text>\n");
    }

    private static List<(int, int)> Runs(RawImage image, int y)
    {
        var runs = new List<(int, int)>();
        var start = -1;
        var offset = y * image.Width * 4;
        for (var x = 0; x < image.Width; x++)
        {
            var i = offset + x * 4;
            var dark = (image.Bgra32[i] * 114 + image.Bgra32[i + 1] * 587 + image.Bgra32[i + 2] * 299) / 1000 < 128;
            if (dark && start < 0) start = x;
            else if (!dark && start >= 0) { runs.Add((start, x)); start = -1; }
        }
        if (start >= 0) runs.Add((start, image.Width));
        return runs;
    }

    // ---------- helpers ----------

    private static string Label(DesignElement e) => string.IsNullOrWhiteSpace(e.Name) ? e.Kind : e.Name;
    private static string N(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
    private static string Esc(string? s) => WebUtility.HtmlEncode(XmlSafe(s ?? string.Empty));

    /// <summary>Drops control characters (they arrive from spreadsheets) that would make the SVG unreadable.</summary>
    private static string XmlSafe(string s)
    {
        var result = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (XmlConvert.IsXmlChar(s[i])) result.Append(s[i]);
            else if (i + 1 < s.Length && char.IsSurrogatePair(s[i], s[i + 1])) result.Append(s[i]).Append(s[++i]);
        }
        return result.ToString();
    }

    /// <summary>"#RRGGBB" or the RGB part of "#AARRGGBB"; the fallback for anything else.</summary>
    private static string Paint(string? hex, string fallback)
    {
        if (!ColorHex.IsValid(hex)) return fallback;
        return hex!.Length == 9 ? "#" + hex[3..] : hex;
    }

    private static string Alpha(string attr, string? hex)
    {
        if (!ColorHex.IsValid(hex) || hex!.Length != 9) return string.Empty;
        var a = Convert.ToInt32(hex[1..3], 16) / 255.0;
        return a >= 0.999 ? string.Empty : $" {attr}-opacity=\"{N(a)}\"";
    }
}
