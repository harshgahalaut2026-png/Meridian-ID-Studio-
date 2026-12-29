using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Meridian.Core.Abstractions;
using Meridian.Core.Imaging;

namespace Meridian.Desktop.Services;

/// <summary>Image processing built on WPF/WIC. Order of operations: rotate, resize, grayscale, encode.</summary>
public sealed class WpfImageService : IImageService
{
    public ImageInfo Inspect(byte[] source)
    {
        using var ms = new MemoryStream(source);
        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var swap = ExifOrientation.SwapsAxes(ExifOrientation.Read(source));
        return new ImageInfo(swap ? frame.PixelHeight : frame.PixelWidth, swap ? frame.PixelWidth : frame.PixelHeight, decoder.CodecInfo?.FriendlyName ?? "Unknown");
    }

    public byte[] Process(byte[] source, ImageEditRequest request)
    {
        var rotation = ImageMath.NormalizeRotation(request.RotateDegrees);

        using (var header = new MemoryStream(source)) Meridian.Desktop.Helpers.SafeBitmap.CheckSize(header);

        BitmapSource image;
        using (var input = new MemoryStream(source))
        {
            image = BitmapFrame.Create(input, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        }

        image = Meridian.Desktop.Helpers.SafeBitmap.Upright(image, ExifOrientation.Read(source));
        if (rotation != 0) image = new TransformedBitmap(image, new RotateTransform(rotation));

        var (w, h) = ImageMath.ComputeTargetSize(image.PixelWidth, image.PixelHeight, request.Width, request.Height, request.KeepAspectRatio);
        if (w != image.PixelWidth || h != image.PixelHeight)
            image = new TransformedBitmap(image, new ScaleTransform((double)w / image.PixelWidth, (double)h / image.PixelHeight));

        if (request.Grayscale)
            image = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
        else if (request.Format == ImageOutputFormat.Jpeg)
            image = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0); // JPEG has no alpha channel

        BitmapEncoder encoder = request.Format == ImageOutputFormat.Jpeg
            ? new JpegBitmapEncoder { QualityLevel = Math.Clamp(request.JpegQuality, 1, 100) }
            : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));

        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}
