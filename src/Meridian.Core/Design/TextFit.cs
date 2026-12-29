namespace Meridian.Core.Design;

/// <summary>Finds the largest text scale (at most 1) that fits, never going below a readable minimum.</summary>
public static class TextFit
{
    public const double MinFontPt = 4;

    public static double Scale(double fontSizePt, Func<double, bool> fits)
    {
        if (fits(1)) return 1;
        var low = Math.Min(1, MinFontPt / Math.Max(fontSizePt, 0.1));
        var high = 1.0;
        for (var i = 0; i < 12; i++)
        {
            var mid = (low + high) / 2;
            if (fits(mid)) low = mid; else high = mid;
        }
        return low;   // still the minimum when nothing fits; the caller clips
    }
}
