using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Meridian.Core.Imaging;

namespace Meridian.Desktop.Helpers;

/// <summary>Loads pictures with their pixel size checked from the header first, so an oversized image is never decoded.</summary>
public static class SafeBitmap
{
    /// <summary>Reads only the header. Throws <see cref="NotSupportedException"/> for images over the limit.</summary>
    public static (int Width, int Height) CheckSize(Stream stream)
    {
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        var size = (frame.PixelWidth, frame.PixelHeight);
        var problem = ImageLimits.Problem(size.PixelWidth, size.PixelHeight);
        if (problem is not null) throw new NotSupportedException(problem);
        return size;
    }

    public static (int Width, int Height) CheckSize(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return CheckSize(stream);
    }

    /// <param name="downscale">Allow very large pictures to be decoded smaller. Keep false when the pixel count sets the printed size.</param>
    public static BitmapSource Load(string path, bool downscale)
    {
        var (width, height) = CheckSize(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri(path, UriKind.Absolute);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (downscale && ImageLimits.DecodeWidth(width, height) is { } decodeWidth) image.DecodePixelWidth = decodeWidth;
        image.EndInit();
        image.Freeze();
        return Upright(image, Orientation(path));
    }

    /// <summary>The pixel size as the picture is shown, with the camera's rotation applied.</summary>
    public static (int Width, int Height) OrientedSize(string path)
    {
        var (w, h) = CheckSize(path);
        return ExifOrientation.SwapsAxes(Orientation(path)) ? (h, w) : (w, h);
    }

    public static int Orientation(string path)
    {
        var buffer = new byte[256 * 1024];   // the EXIF block sits near the start of the file
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return ExifOrientation.Read(buffer.AsSpan(0, read));
    }

    /// <summary>Applies an EXIF orientation in memory; the file is not changed.</summary>
    public static BitmapSource Upright(BitmapSource source, int orientation)
    {
        var (angle, mirror) = orientation switch
        {
            2 => (0, true), 3 => (180, false), 4 => (180, true), 5 => (90, true),
            6 => (90, false), 7 => (270, true), 8 => (270, false), _ => (0, false)
        };
        var result = source;
        if (angle != 0) result = new TransformedBitmap(result, new RotateTransform(angle));
        if (mirror) result = new TransformedBitmap(result, new ScaleTransform(-1, 1));
        if (!ReferenceEquals(result, source)) result.Freeze();
        return result;
    }
}
