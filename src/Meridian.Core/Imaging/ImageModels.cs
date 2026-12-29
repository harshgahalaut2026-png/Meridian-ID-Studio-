namespace Meridian.Core.Imaging;

public enum ImageOutputFormat { Png, Jpeg }

public sealed record ImageEditRequest(
    int? Width = null, int? Height = null, bool KeepAspectRatio = true,
    int RotateDegrees = 0, bool Grayscale = false,
    ImageOutputFormat Format = ImageOutputFormat.Png, int JpegQuality = 90);

public sealed record ImageInfo(int Width, int Height, string Format);

public static class ImageMath
{
    public const int MaxDimension = 16_384;

    /// <summary>Computes the output size. With KeepAspectRatio and both bounds, the image is fitted inside them.</summary>
    public static (int Width, int Height) ComputeTargetSize(int srcW, int srcH, int? w, int? h, bool keepAspect)
    {
        if (srcW < 1 || srcH < 1) throw new ArgumentOutOfRangeException(nameof(srcW), "Source size must be positive.");
        if (w is <= 0 || h is <= 0) throw new ArgumentException("Width and height must be positive.");

        int tw, th;
        if (w is null && h is null) { tw = srcW; th = srcH; }
        else if (!keepAspect) { tw = w ?? srcW; th = h ?? srcH; }
        else if (w is not null && h is not null)
        {
            var scale = Math.Min((double)w.Value / srcW, (double)h.Value / srcH);
            tw = (int)Math.Round(srcW * scale); th = (int)Math.Round(srcH * scale);
        }
        else if (w is not null) { tw = w.Value; th = (int)Math.Round(srcH * (double)tw / srcW); }
        else { th = h!.Value; tw = (int)Math.Round(srcW * (double)th / srcH); }

        tw = Math.Max(1, tw); th = Math.Max(1, th);
        if (tw > MaxDimension || th > MaxDimension)
            throw new ArgumentException($"Output size may not exceed {MaxDimension} pixels per side.");
        return (tw, th);
    }

    /// <summary>Normalises to 0, 90, 180 or 270; throws for anything else.</summary>
    public static int NormalizeRotation(int degrees)
    {
        var d = ((degrees % 360) + 360) % 360;
        if (d % 90 != 0) throw new ArgumentException("Rotation must be a multiple of 90 degrees.");
        return d;
    }
}
