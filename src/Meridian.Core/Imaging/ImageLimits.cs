namespace Meridian.Core.Imaging;

/// <summary>Bounds on decoded images: a small compressed file can unpack to gigabytes of pixels.</summary>
public static class ImageLimits
{
    public const long MaxSourcePixels = 100_000_000;
    /// <summary>Longest side kept when a picture is drawn scaled on a card (a CR80 card at 1200 dpi is about 4,050 px wide).</summary>
    public const int MaxDecodeSide = 6_000;

    /// <returns>A message when the image must not be decoded, otherwise null.</returns>
    public static string? Problem(int width, int height) =>
        width < 1 || height < 1 ? "the image has no pixels"
        : (long)width * height > MaxSourcePixels ? $"the image is {width} x {height} pixels; the limit is {MaxSourcePixels / 1_000_000} megapixels"
        : null;

    /// <summary>The width to decode at so that neither side exceeds <paramref name="maxSide"/>; null to decode at full size.</summary>
    public static int? DecodeWidth(int width, int height, int maxSide = MaxDecodeSide)
    {
        var longest = Math.Max(width, height);
        return longest <= maxSide ? null : Math.Max(1, (int)((long)width * maxSide / longest));
    }
}
