using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Meridian.Core.Design;
using Meridian.Desktop.Helpers;

namespace Meridian.Desktop.Rendering;

/// <summary>
/// The one text drawing routine, used by the designer canvas and by PNG/JPEG/PDF/print output so they cannot drift apart.
/// Normal text uses FormattedText. Letter-spaced text is drawn glyph by glyph (FormattedText has no tracking); scripts that
/// need shaping stay on the normal path, without the spacing, so their letters remain joined.
/// </summary>
internal sealed class TextPainter
{
    private const double MmPerPt = 25.4 / 72.0;

    private readonly TextElement _t;
    private readonly Rect _rect;
    private readonly double _ppm;
    private readonly Func<string, Brush> _brush;
    private readonly double _pixelsPerDip;
    private readonly string _text;
    private readonly IReadOnlyList<RichSpan> _spans;
    private readonly Typeface _typeface;

    private TextPainter(TextElement t, Rect rect, double ppm, Func<string, Brush> brush, double pixelsPerDip)
    {
        _t = t;
        _rect = rect;
        _ppm = ppm;
        _brush = brush;
        _pixelsPerDip = pixelsPerDip;
        (_text, _spans) = RichTextFormatting.Resolve(t);
        _typeface = new Typeface(new FontFamily(t.FontFamily), t.Italic ? FontStyles.Italic : FontStyles.Normal,
            t.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
    }

    private bool UseSpacing => _t.LetterSpacingPt != 0 && !SpacedTextLayout.NeedsShaping(_text);
    private double LineFactor => Math.Clamp(_t.LineSpacing, 0.5, 3);
    private double EmPx(double scale) => Math.Max(1.0, _t.FontSizePt * MmPerPt * _ppm * scale);

    public static void Draw(DrawingContext dc, TextElement t, Rect rect, double ppm, Func<string, Brush> brush, double pixelsPerDip)
    {
        var boxFill = string.IsNullOrWhiteSpace(t.BoxFillHex) ? null : brush(t.BoxFillHex);
        var boxPen = string.IsNullOrWhiteSpace(t.BoxBorderHex) || t.BoxBorderWidthMm <= 0 ? null
            : new Pen(brush(t.BoxBorderHex), t.BoxBorderWidthMm * ppm);
        var radius = Math.Max(0, t.BoxCornerRadiusMm * ppm);
        if (boxFill is not null || boxPen is not null) dc.DrawRoundedRectangle(boxFill, boxPen, rect, radius, radius);

        var painter = new TextPainter(t, rect, ppm, brush, pixelsPerDip);
        if (painter._text.Length == 0) return;
        var scale = t.AutoSize ? TextFit.Scale(t.FontSizePt, painter.Fits) : 1;
        dc.PushClip(new RectangleGeometry(rect));
        if (painter.UseSpacing) painter.DrawSpaced(dc, scale);
        else
        {
            var ft = painter.Formatted(scale);
            dc.DrawText(ft, new Point(rect.X, rect.Y + painter.Offset(ft.Height)));
        }
        dc.Pop();
    }

    /// <summary>Measured with the real font: true when text is cut off, even at the smallest shrink-to-fit size.</summary>
    public static bool Overflows(TextElement t)
    {
        const double ppm = 10;
        var painter = new TextPainter(t, new Rect(0, 0, Math.Max(1, t.Width * ppm), Math.Max(1, t.Height * ppm)), ppm, _ => Brushes.Black, 1.0);
        if (painter._text.Length == 0) return false;
        var smallest = t.AutoSize ? Math.Min(1, TextFit.MinFontPt / Math.Max(t.FontSizePt, 0.1)) : 1;
        return !painter.Fits(smallest);
    }

    private double Offset(double height) => _t.VerticalAlign switch
    {
        VerticalAlign.Top => 0.0,
        VerticalAlign.Middle => (_rect.Height - height) / 2,
        _ => _rect.Height - height
    };

    private FormattedText Formatted(double scale)
    {
        var emPx = _t.FontSizePt * MmPerPt * _ppm;
        emPx = Math.Max(1.0, emPx);
        var ft = new FormattedText(_text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _typeface, emPx * scale,
            _brush(_t.ColorHex), _pixelsPerDip)
        {
            MaxTextWidth = Math.Max(1, _rect.Width),
            TextAlignment = _t.HorizontalAlign switch
            {
                HorizontalAlign.Left => TextAlignment.Left,
                HorizontalAlign.Center => TextAlignment.Center,
                HorizontalAlign.Right => TextAlignment.Right,
                _ => TextAlignment.Justify
            }
        };
        if (!_t.Wrap || !_t.Multiline)
        {
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming.CharacterEllipsis;
        }
        if (_t.Underline) ft.SetTextDecorations(TextDecorations.Underline);
        if (_spans.Count > 0) RichTextFormatting.Apply(ft, _spans, _ppm * scale, _brush);
        if (_t.LineSpacing != 1) ft.LineHeight = emPx * scale * _typeface.FontFamily.LineSpacing * LineFactor;
        return ft;
    }

    private bool Fits(double scale)
    {
        if (UseSpacing)
        {
            var lines = Spaced(scale);
            return lines.All(l => l.Line.Width <= _rect.Width + 0.5) && lines.Sum(l => l.Height) <= _rect.Height + 0.5;
        }
        var probe = Formatted(scale);
        if (probe.MaxLineCount == 1)
        {
            // Measured without a width limit, otherwise the ellipsis would hide the overflow.
            probe.Trimming = TextTrimming.None;
            probe.MaxTextWidth = 0;
            probe.MaxLineCount = int.MaxValue;
            return probe.WidthIncludingTrailingWhitespace <= _rect.Width && probe.Height <= _rect.Height;
        }
        return probe.MinWidth <= _rect.Width && probe.Height <= _rect.Height;
    }

    private sealed record Glyph(FormattedText Text, double Em, bool Underline, Brush Brush);

    private Glyph Measure(string value, RichSpan? span, double scale)
    {
        var em = span?.SizePt is { } pt ? Math.Max(1.0, pt * MmPerPt * _ppm * scale) : EmPx(scale);
        var brush = _brush(span?.ColorHex ?? _t.ColorHex);
        var typeface = span is null ? _typeface : new Typeface(_typeface.FontFamily,
            span.Italic || _t.Italic ? FontStyles.Italic : FontStyles.Normal,
            span.Bold || _t.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        var text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, em, brush, _pixelsPerDip);
        return new Glyph(text, em, _t.Underline || (span?.Underline ?? false), brush);
    }

    private List<(LayoutLine Line, double Height, List<Glyph> Glyphs)> Spaced(double scale)
    {
        var spacing = Math.Clamp(_t.LetterSpacingPt, -2, 20) * MmPerPt * _ppm * scale;
        var cache = new Dictionary<(string, RichSpan?), Glyph>();
        Glyph Get(string value, RichSpan? span)
        {
            if (!cache.TryGetValue((value, span), out var glyph)) cache[(value, span)] = glyph = Measure(value, span, scale);
            return glyph;
        }

        var wrap = _t.Wrap && _t.Multiline;
        var lines = SpacedTextLayout.Layout(_text, _spans, _rect.Width, wrap, spacing,
            (value, span) => Get(value, span).Text.WidthIncludingTrailingWhitespace);
        return lines.Take(wrap ? lines.Count : 1).Select(line =>
        {
            var glyphs = line.Glyphs.Select(g => Get(g.Text, g.Span)).ToList();
            var em = glyphs.Count == 0 ? EmPx(scale) : glyphs.Max(g => g.Em);
            return (line, em * _typeface.FontFamily.LineSpacing * LineFactor, glyphs);
        }).ToList();
    }

    private void DrawSpaced(DrawingContext dc, double scale)
    {
        var spacing = Math.Clamp(_t.LetterSpacingPt, -2, 20) * MmPerPt * _ppm * scale;
        var lines = Spaced(scale);
        var y = _rect.Y + Offset(lines.Sum(l => l.Height));
        foreach (var (line, height, glyphs) in lines)
        {
            var spaces = line.Glyphs.Count(g => g.Text == " ");
            var extra = _t.HorizontalAlign == HorizontalAlign.Justify && !line.EndsParagraph && spaces > 0
                ? Math.Max(0, _rect.Width - line.Width) / spaces : 0;
            var x = _rect.X + _t.HorizontalAlign switch
            {
                HorizontalAlign.Center => (_rect.Width - line.Width) / 2,
                HorizontalAlign.Right => _rect.Width - line.Width,
                _ => 0.0
            };
            var baseline = glyphs.Count == 0 ? 0 : glyphs.Max(g => g.Text.Baseline);
            for (var i = 0; i < glyphs.Count; i++)
            {
                var glyph = glyphs[i];
                dc.DrawText(glyph.Text, new Point(x, y + baseline - glyph.Text.Baseline));
                var step = line.Glyphs[i].Advance + spacing + (line.Glyphs[i].Text == " " ? extra : 0);
                if (glyph.Underline)
                {
                    var width = i == glyphs.Count - 1 ? line.Glyphs[i].Advance : step;
                    dc.DrawRectangle(glyph.Brush, null, new Rect(x, y + baseline + glyph.Em * 0.1, Math.Max(0, width), Math.Max(0.5, glyph.Em / 14)));
                }
                x += step;
            }
            y += height;
        }
    }
}
