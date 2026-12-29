using System.Globalization;

namespace Meridian.Core.Barcode;

/// <summary>Colour handling for barcodes: parsing "#RRGGBB" / "#AARRGGBB", recolouring a black-and-white code and checking that the result stays scannable.</summary>
public static class BarcodeColors
{
    public readonly record struct Argb(byte A, byte R, byte G, byte B);

    /// <summary>Parses "#RRGGBB" or "#AARRGGBB" (the format WPF uses). Empty text is treated as fully transparent.</summary>
    public static bool TryParse(string? hex, out Argb color)
    {
        color = new Argb(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(hex)) return true;
        var h = hex.Trim();
        if (h.Length is not (7 or 9) || h[0] != '#') return false;
        if (!uint.TryParse(h.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        color = h.Length == 7
            ? new Argb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : new Argb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static bool IsDefault(string? fg, string? bg) =>
        (string.IsNullOrWhiteSpace(fg) || string.Equals(fg, "#000000", StringComparison.OrdinalIgnoreCase))
        && (bg is null || string.Equals(bg, "#FFFFFF", StringComparison.OrdinalIgnoreCase));

    /// <summary>Maps the dark pixels of a black-and-white code to <paramref name="fgHex"/> and the light ones to <paramref name="bgHex"/> (straight, non-premultiplied BGRA).</summary>
    public static RawImage Apply(RawImage source, string? fgHex, string? bgHex)
    {
        if (IsDefault(fgHex, bgHex)) return source;
        if (!TryParse(fgHex ?? "#000000", out var fg)) throw new BarcodeException($"'{fgHex}' is not a valid foreground colour (use #RRGGBB).");
        if (!TryParse(bgHex, out var bg)) throw new BarcodeException($"'{bgHex}' is not a valid background colour (use #RRGGBB, or empty for transparent).");
        if (string.IsNullOrWhiteSpace(fgHex)) fg = new Argb(255, 0, 0, 0);
        // an empty background keeps the foreground's RGB so edges do not get a dark fringe
        if (string.IsNullOrWhiteSpace(bgHex)) bg = new Argb(0, fg.R, fg.G, fg.B);

        var src = source.Bgra32;
        var dst = new byte[src.Length];
        for (var i = 0; i + 3 < src.Length; i += 4)
        {
            var lum = (src[i] * 114 + src[i + 1] * 587 + src[i + 2] * 299) / 1000;   // 0 dark .. 255 light
            var t = lum / 255.0;
            dst[i] = Mix(fg.B, bg.B, t);
            dst[i + 1] = Mix(fg.G, bg.G, t);
            dst[i + 2] = Mix(fg.R, bg.R, t);
            dst[i + 3] = Mix(fg.A, bg.A, t);
        }
        return new RawImage(source.Width, source.Height, dst);
    }

    private static byte Mix(byte dark, byte light, double t) => (byte)Math.Round(dark * (1 - t) + light * t);

    /// <summary>WCAG-style contrast ratio between two opaque colours (1 = identical, 21 = black on white).</summary>
    public static double ContrastRatio(Argb a, Argb b)
    {
        var la = Luminance(a); var lb = Luminance(b);
        var hi = Math.Max(la, lb); var lo = Math.Min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static double Luminance(Argb c)
    {
        static double Lin(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    /// <returns>A message when the colours are invalid or have too little contrast to scan, otherwise null. Used to block export.</returns>
    public static string? ContrastProblem(string? fgHex, string? bgHex)
    {
        if (!TryParse(fgHex ?? "#000000", out var fg) || !TryParse(bgHex, out var bg)) return "A barcode colour is not valid.";
        if (string.IsNullOrWhiteSpace(bgHex)) return null;   // transparent: depends on what is behind it
        var ratio = ContrastRatio(fg, bg);
        return ratio < 3.0 ? $"The barcode colours have too little contrast (ratio {ratio:0.0}:1, at least 3:1 is needed to scan reliably)." : null;
    }

    /// <returns>A message when the colours are unlikely to scan: too little contrast, or bars lighter than the background (inverted codes are unreadable for many scanners).</returns>
    public static string? ScanWarning(string? fgHex, string? bgHex)
    {
        var problem = ContrastProblem(fgHex, bgHex);
        if (problem is not null) return problem;
        if (!TryParse(fgHex ?? "#000000", out var fg) || !TryParse(bgHex, out var bg) || string.IsNullOrWhiteSpace(bgHex)) return null;
        return Luminance(fg) > Luminance(bg) ? "The bars are lighter than the background (inverted); many scanners cannot read inverted codes." : null;
    }
}
