using Meridian.Core.Barcode;
using Meridian.Core.Imaging;

namespace Meridian.Core.Reconstruction;

/// <summary>Small pixel helpers on <see cref="RawImage"/> (BGRA). Every method returns a new image; inputs are never modified.</summary>
public static class ImageOps
{
    public const int MaxPixels = 64_000_000;

    public static void Validate(RawImage image)
    {
        if (image.Width < 1 || image.Height < 1) throw new ReconstructionException("The image has no pixels.");
        if ((long)image.Width * image.Height > MaxPixels)
            throw new ReconstructionException($"The image is too large ({image.Width} x {image.Height}). The limit is {MaxPixels / 1_000_000} megapixels.");
        if (image.Bgra32.Length < (long)image.Width * image.Height * 4) throw new ReconstructionException("The image data is incomplete.");
    }

    public static RawImage Crop(RawImage src, int x, int y, int w, int h)
    {
        x = Math.Clamp(x, 0, src.Width - 1);
        y = Math.Clamp(y, 0, src.Height - 1);
        w = Math.Clamp(w, 1, src.Width - x);
        h = Math.Clamp(h, 1, src.Height - y);
        var data = new byte[w * h * 4];
        for (var row = 0; row < h; row++)
            Buffer.BlockCopy(src.Bgra32, ((y + row) * src.Width + x) * 4, data, row * w * 4, w * 4);
        return new RawImage(w, h, data);
    }

    /// <summary>Box-average downscale by a whole factor so the longest side is at most <paramref name="maxSide"/>. scale = source pixels per result pixel.</summary>
    public static RawImage Downscale(RawImage src, int maxSide, out int scale)
    {
        var longest = Math.Max(src.Width, src.Height);
        scale = Math.Max(1, (int)Math.Ceiling(longest / (double)maxSide));
        if (scale == 1) return src;
        var w = Math.Max(1, src.Width / scale);
        var h = Math.Max(1, src.Height / scale);
        var data = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                int b = 0, g = 0, r = 0, a = 0, n = 0;
                for (var dy = 0; dy < scale; dy++)
                {
                    var sy = y * scale + dy;
                    if (sy >= src.Height) break;
                    for (var dx = 0; dx < scale; dx++)
                    {
                        var sx = x * scale + dx;
                        if (sx >= src.Width) break;
                        var i = (sy * src.Width + sx) * 4;
                        b += src.Bgra32[i]; g += src.Bgra32[i + 1]; r += src.Bgra32[i + 2]; a += src.Bgra32[i + 3]; n++;
                    }
                }
                var o = (y * w + x) * 4;
                data[o] = (byte)(b / n); data[o + 1] = (byte)(g / n); data[o + 2] = (byte)(r / n); data[o + 3] = (byte)(a / n);
            }
        return new RawImage(w, h, data);
    }

    /// <summary>Nearest-neighbour resample to an exact size (used for comparisons, not for output).</summary>
    public static RawImage ResizeNearest(RawImage src, int w, int h)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        var data = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var sy = Math.Min(src.Height - 1, (int)((long)y * src.Height / h));
            for (var x = 0; x < w; x++)
            {
                var sx = Math.Min(src.Width - 1, (int)((long)x * src.Width / w));
                Buffer.BlockCopy(src.Bgra32, (sy * src.Width + sx) * 4, data, (y * w + x) * 4, 4);
            }
        }
        return new RawImage(w, h, data);
    }

    /// <summary>Rotates clockwise by 0, 90, 180 or 270 degrees.</summary>
    public static RawImage Rotate(RawImage src, int degrees)
    {
        degrees = ((degrees % 360) + 360) % 360;
        if (degrees == 0) return src;
        if (degrees % 90 != 0) throw new ArgumentException("Only multiples of 90 degrees are supported.", nameof(degrees));
        var (w, h) = degrees == 180 ? (src.Width, src.Height) : (src.Height, src.Width);
        var data = new byte[w * h * 4];
        for (var y = 0; y < src.Height; y++)
            for (var x = 0; x < src.Width; x++)
            {
                int nx, ny;
                switch (degrees)
                {
                    case 90: nx = src.Height - 1 - y; ny = x; break;
                    case 180: nx = src.Width - 1 - x; ny = src.Height - 1 - y; break;
                    default: nx = y; ny = src.Width - 1 - x; break;
                }
                Buffer.BlockCopy(src.Bgra32, (y * src.Width + x) * 4, data, (ny * w + nx) * 4, 4);
            }
        return new RawImage(w, h, data);
    }

    /// <summary>RGB (3 bytes per pixel) with transparency composited on white.</summary>
    public static byte[] ToRgb(RawImage src)
    {
        var n = src.Width * src.Height;
        var rgb = new byte[n * 3];
        for (var i = 0; i < n; i++)
        {
            int a = src.Bgra32[i * 4 + 3];
            for (var c = 0; c < 3; c++)
            {
                int v = src.Bgra32[i * 4 + (2 - c)];
                // Treat the input as straight (non-premultiplied) alpha; composite over white.
                rgb[i * 3 + c] = (byte)((v * a + 255 * (255 - a)) / 255);
            }
        }
        return rgb;
    }

    public static byte[] ToPng(RawImage src)
    {
        // Flatten onto white so cropped regions never carry stray transparency.
        var rgb = ToRgb(src);
        var bgra = new byte[src.Width * src.Height * 4];
        for (var i = 0; i < src.Width * src.Height; i++)
        {
            bgra[i * 4] = rgb[i * 3 + 2]; bgra[i * 4 + 1] = rgb[i * 3 + 1]; bgra[i * 4 + 2] = rgb[i * 3]; bgra[i * 4 + 3] = 255;
        }
        return PngEncoder.EncodeBgra(src.Width, src.Height, bgra);
    }

    public static string Hex(int r, int g, int b) => $"#{r:X2}{g:X2}{b:X2}";

    public static bool TryParseHex(string? hex, out int r, out int g, out int b)
    {
        r = g = b = 0;
        if (string.IsNullOrEmpty(hex) || hex.Length < 7 || hex[0] != '#') return false;
        return int.TryParse(hex.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, null, out r)
            && int.TryParse(hex.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, null, out g)
            && int.TryParse(hex.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, null, out b);
    }
}

/// <summary>Measured comparison of two renderings of the same design. This is a pixel statistic, not an accuracy claim.</summary>
public static class ImageSimilarity
{
    /// <summary>
    /// 1 - (mean absolute RGB difference / 255) after resampling both images to the same size.
    /// 1.0 means pixel-identical at the comparison size. It says nothing about whether text was read correctly.
    /// </summary>
    public static double PixelSimilarity(RawImage a, RawImage b, int maxSide = 192)
    {
        var small = ImageOps.Downscale(a, maxSide, out _);
        var other = ImageOps.ResizeNearest(ImageOps.Downscale(b, Math.Max(maxSide, 1), out _), small.Width, small.Height);
        var ra = ImageOps.ToRgb(small);
        var rb = ImageOps.ToRgb(other);
        long sum = 0;
        for (var i = 0; i < ra.Length; i++) sum += Math.Abs(ra[i] - rb[i]);
        return 1.0 - (double)sum / ra.Length / 255.0;
    }
}
