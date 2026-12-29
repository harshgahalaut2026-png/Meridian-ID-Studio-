using System.Windows;
using System.Windows.Media;
using Meridian.Core.Design;

namespace Meridian.Desktop.Helpers;

/// <summary>Shared by the canvas and the export renderer so rich text looks the same on screen and in the output.</summary>
internal static class RichTextFormatting
{
    /// <summary>The text to draw (markup removed when rich text is on) and its formatted stretches.</summary>
    public static (string Text, IReadOnlyList<RichSpan> Spans) Resolve(TextElement t)
    {
        var source = t.Text ?? string.Empty;
        // newlines are replaced BEFORE parsing so span offsets still match the plain text
        if (!t.Multiline) source = source.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        if (!t.RichText) return (source, Array.Empty<RichSpan>());
        var parsed = RichTextMarkup.Parse(source);
        return (parsed.PlainText, parsed.Spans);
    }

    public static void Apply(FormattedText ft, IReadOnlyList<RichSpan> spans, double ppm, Func<string, Brush> brushFor)
    {
        foreach (var s in spans)
        {
            if (s.Length <= 0 || s.Start < 0) continue;
            if (s.Bold) ft.SetFontWeight(FontWeights.Bold, s.Start, s.Length);
            if (s.Italic) ft.SetFontStyle(FontStyles.Italic, s.Start, s.Length);
            if (s.Underline) ft.SetTextDecorations(TextDecorations.Underline, s.Start, s.Length);
            if (s.ColorHex is not null) ft.SetForegroundBrush(brushFor(s.ColorHex), s.Start, s.Length);
            if (s.SizePt is { } pt) ft.SetFontSize(Math.Max(1.0, pt * 25.4 / 72.0 * ppm), s.Start, s.Length);
        }
    }
}
