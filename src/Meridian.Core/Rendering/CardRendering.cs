using Meridian.Core.Barcode;
using Meridian.Core.Design;

namespace Meridian.Core.Rendering;

/// <summary>A card could not be drawn (unreadable image, a barcode value that cannot be encoded, invalid size). The message is safe to show.</summary>
public sealed class CardRenderException : Exception
{
    public CardRenderException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Draws one side of a card design to a PNG image. The WPF implementation lives in Meridian.Desktop.</summary>
public interface ICardImageRenderer
{
    /// <param name="strict">When true, anything that would leave a visible error marker on the card (missing image, bad barcode) throws
    /// <see cref="CardRenderException"/> instead, so a defective card is never exported silently.</param>
    Task<byte[]> RenderPngAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default);

    /// <summary>Renders to JPEG (always opaque, drawn on the surface's background colour). <paramref name="quality"/> is 1-100.</summary>
    Task<byte[]> RenderJpegAsync(CardDesign design, CardSide side, int dpi, bool strict, int quality, CancellationToken ct = default) =>
        throw new NotSupportedException("This renderer cannot write JPEG.");

    /// <summary>Renders to a PNG whose background is transparent (the surface background colour is not painted).</summary>
    Task<byte[]> RenderTransparentPngAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default) =>
        throw new NotSupportedException("This renderer cannot write transparent PNG.");

    /// <summary>Renders to premultiplied BGRA pixels (used for PDF pages and print sheets).</summary>
    Task<RawImage> RenderRawAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default) =>
        throw new NotSupportedException("This renderer cannot produce raw pixels.");
}

public enum CardImageFormat { Png, Jpeg, Svg, Pdf }

public static class CardImageFormats
{
    public static string Extension(CardImageFormat f) => f switch { CardImageFormat.Png => ".png", CardImageFormat.Jpeg => ".jpg", CardImageFormat.Svg => ".svg", _ => ".pdf" };
    public static string Label(CardImageFormat f) => f switch { CardImageFormat.Png => "PNG", CardImageFormat.Jpeg => "JPEG", CardImageFormat.Svg => "SVG", _ => "PDF" };
}

public static class CardRenderMath
{
    public const double MmPerInch = 25.4;
    public const int MinDpi = 72;
    public const int MaxDpi = 1200;
    public const int MaxSidePixels = 10_000;
    public const long MaxTotalPixels = 60_000_000;

    /// <summary>Pixel size of a card at the given resolution (rounded to whole pixels, at least 1).</summary>
    public static (int Width, int Height) PixelSize(CardSize size, int dpi) =>
        (Math.Max(1, (int)Math.Round(size.WidthMm / MmPerInch * dpi)), Math.Max(1, (int)Math.Round(size.HeightMm / MmPerInch * dpi)));

    /// <summary>Pixels per millimetre at the given resolution.</summary>
    public static double PixelsPerMm(int dpi) => dpi / MmPerInch;

    /// <summary>Throws <see cref="CardRenderException"/> for sizes or resolutions that cannot be rendered reliably.</summary>
    public static (int Width, int Height) Validate(CardSize size, int dpi)
    {
        if (!size.IsValid)
            throw new CardRenderException($"The card size {size.WidthMm} x {size.HeightMm} mm is not supported.");
        if (dpi < MinDpi || dpi > MaxDpi)
            throw new CardRenderException($"The resolution must be between {MinDpi} and {MaxDpi} dpi.");
        var (w, h) = PixelSize(size, dpi);
        if (w > MaxSidePixels || h > MaxSidePixels || (long)w * h > MaxTotalPixels)
            throw new CardRenderException($"At {dpi} dpi this card would be {w} x {h} pixels, which is too large. Choose a lower resolution.");
        return (w, h);
    }
}
