namespace Meridian.Core.Design;

public enum LengthUnit { Millimetre, Inch, Pixel }

/// <summary>Conversion between the units a card size can be entered in. Pixels need a resolution (pixels per inch).</summary>
public static class LengthUnits
{
    public const double MmPerInch = 25.4;

    public static string Label(LengthUnit unit) => unit switch { LengthUnit.Inch => "in", LengthUnit.Pixel => "px", _ => "mm" };

    public static double ToMm(double value, LengthUnit unit, int dpi = 300)
    {
        if (unit == LengthUnit.Pixel && dpi <= 0) throw new ArgumentOutOfRangeException(nameof(dpi), "Pixels need a resolution greater than zero.");
        return unit switch
        {
            LengthUnit.Inch => value * MmPerInch,
            LengthUnit.Pixel => value / dpi * MmPerInch,
            _ => value
        };
    }

    public static double FromMm(double mm, LengthUnit unit, int dpi = 300)
    {
        if (unit == LengthUnit.Pixel && dpi <= 0) throw new ArgumentOutOfRangeException(nameof(dpi), "Pixels need a resolution greater than zero.");
        return unit switch
        {
            LengthUnit.Inch => mm / MmPerInch,
            LengthUnit.Pixel => mm / MmPerInch * dpi,
            _ => mm
        };
    }
}
