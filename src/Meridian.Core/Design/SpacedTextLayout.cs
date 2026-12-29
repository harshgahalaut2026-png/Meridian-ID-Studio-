using System.Globalization;

namespace Meridian.Core.Design;

/// <summary>One user-perceived character, the rich-text span it belongs to (if any) and its width.</summary>
public sealed record LayoutGlyph(string Text, RichSpan? Span, double Advance);

public sealed record LayoutLine(IReadOnlyList<LayoutGlyph> Glyphs, double Width, bool EndsParagraph);

/// <summary>
/// Line breaking for text that is drawn glyph by glyph (letter spacing) or written to SVG. Widths come from the caller,
/// so the designer measures real fonts and SVG export uses an estimate.
/// </summary>
public static class SpacedTextLayout
{
    /// <param name="text">Plain text (markup already removed); span offsets index into it.</param>
    public static IReadOnlyList<LayoutLine> Layout(string text, IReadOnlyList<RichSpan> spans, double maxWidth, bool wrap,
        double spacing, Func<string, RichSpan?, double> advance)
    {
        var lines = new List<LayoutLine>();
        var current = new List<LayoutGlyph>();

        double Width(List<LayoutGlyph> g) => g.Count == 0 ? 0 : g.Sum(x => x.Advance) + spacing * (g.Count - 1);

        void Emit(List<LayoutGlyph> glyphs, bool endsParagraph)
        {
            while (glyphs.Count > 0 && glyphs[^1].Text == " ") glyphs.RemoveAt(glyphs.Count - 1);
            lines.Add(new LayoutLine(glyphs, Width(glyphs), endsParagraph));
        }

        var elements = StringInfo.GetTextElementEnumerator(text ?? string.Empty);
        while (elements.MoveNext())
        {
            var value = elements.GetTextElement();
            if (value is "\n" or "\r\n" or "\r")
            {
                Emit(current, true);
                current = new List<LayoutGlyph>();
                continue;
            }
            var at = elements.ElementIndex;
            var span = spans.FirstOrDefault(s => at >= s.Start && at < s.Start + s.Length);
            current.Add(new LayoutGlyph(value, span, advance(value, span)));
            if (!wrap || value == " " || Width(current) <= maxWidth + 1e-6) continue;

            var space = current.FindLastIndex(g => g.Text == " ");
            if (space < 0) continue;   // a single word wider than the box stays whole (it is clipped when drawn)
            var rest = current.GetRange(space + 1, current.Count - space - 1);
            Emit(current.GetRange(0, space), false);
            current = rest;
        }
        Emit(current, true);
        return lines;
    }

    /// <summary>
    /// True for scripts whose letters join or reorder (Hebrew, Arabic, Indic, South-East Asian). Splitting them into
    /// separate glyphs would corrupt the text, so letter spacing is not applied to them.
    /// </summary>
    public static bool NeedsShaping(string? text) => text is not null && text.Any(c =>
        c is (>= '\u0590' and <= '\u08FF') or (>= '\u0900' and <= '\u109F') or (>= '\u1780' and <= '\u17FF')
            or (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFF'));
}
