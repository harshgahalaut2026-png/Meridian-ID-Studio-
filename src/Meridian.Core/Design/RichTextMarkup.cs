using System.Globalization;
using System.Text;

namespace Meridian.Core.Design;

/// <summary>A formatted stretch of the plain text (offsets index into <see cref="RichTextResult.PlainText"/>).</summary>
public sealed record RichSpan(int Start, int Length, bool Bold, bool Italic, bool Underline, string? ColorHex, double? SizePt);

public sealed record RichTextResult(string PlainText, IReadOnlyList<RichSpan> Spans);

/// <summary>
/// Minimal inline markup for rich text: &lt;b&gt;, &lt;i&gt;, &lt;u&gt;, &lt;color=#RRGGBB&gt; and &lt;size=NN&gt; (each closed by its slash tag).
/// Unknown or unbalanced tags are kept as literal text so no user text is ever lost. Use \&lt; to write a literal "&lt;".
/// </summary>
public static class RichTextMarkup
{
    public static RichTextResult Parse(string? markup)
    {
        var text = markup ?? string.Empty;
        var plain = new StringBuilder();
        var spans = new List<RichSpan>();
        bool bold = false, italic = false, underline = false;
        var colors = new Stack<string>();
        var sizes = new Stack<double>();
        var runStart = 0;

        void Flush()
        {
            if (plain.Length > runStart)
                spans.Add(new RichSpan(runStart, plain.Length - runStart, bold, italic, underline, colors.Count > 0 ? colors.Peek() : null, sizes.Count > 0 ? sizes.Peek() : null));
            runStart = plain.Length;
        }

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\\' && i + 1 < text.Length && text[i + 1] == '<') { plain.Append('<'); i++; continue; }
            if (ch == '<')
            {
                var close = text.IndexOf('>', i + 1);
                if (close > i)
                {
                    var tag = text.Substring(i + 1, close - i - 1).Trim();
                    if (TryApply(tag, ref bold, ref italic, ref underline, colors, sizes, Flush))
                    {
                        i = close;
                        continue;
                    }
                }
            }
            plain.Append(ch);
        }
        Flush();
        return new RichTextResult(plain.ToString(), spans);
    }

    /// <summary>Text without any markup (what a plain-text consumer should show).</summary>
    public static string Strip(string? markup) => Parse(markup).PlainText;

    private static bool TryApply(string tag, ref bool bold, ref bool italic, ref bool underline, Stack<string> colors, Stack<double> sizes, Action flush)
    {
        var lower = tag.ToLowerInvariant();
        switch (lower)
        {
            case "b": flush(); bold = true; return true;
            case "/b": flush(); bold = false; return true;
            case "i": flush(); italic = true; return true;
            case "/i": flush(); italic = false; return true;
            case "u": flush(); underline = true; return true;
            case "/u": flush(); underline = false; return true;
            case "/color": if (colors.Count == 0) return false; flush(); colors.Pop(); return true;
            case "/size": if (sizes.Count == 0) return false; flush(); sizes.Pop(); return true;
        }
        if (lower.StartsWith("color=", StringComparison.Ordinal))
        {
            var value = tag[6..].Trim();
            if (!ColorHex.IsValid(value)) return false;
            flush(); colors.Push(value); return true;
        }
        if (lower.StartsWith("size=", StringComparison.Ordinal))
        {
            if (!double.TryParse(tag[5..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pt) || pt < 1 || pt > 300) return false;
            flush(); sizes.Push(pt); return true;
        }
        return false;
    }
}
