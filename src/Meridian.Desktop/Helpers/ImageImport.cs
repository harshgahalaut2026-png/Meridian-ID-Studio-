using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Meridian.Core.Barcode;
using Meridian.Core.Imaging;
using Meridian.Core.Reconstruction;

namespace Meridian.Desktop.Helpers;

public sealed record ImportedImage(RawImage Image, double Dpi, bool DpiAssumed, string FileName, string Format);

/// <summary>Validated, read-only image import for the reconstruction workspace. The file is read into memory and never modified or locked.</summary>
public static class ImageImport
{
    public const long MaxFileBytes = 100L * 1024 * 1024;
    private static readonly string[] Allowed = { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff" };

    public const string DialogFilter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff";

    public static ImportedImage Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new ReconstructionException("The file no longer exists.");
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (Array.IndexOf(Allowed, ext) < 0) throw new ReconstructionException($"'{ext}' files are not supported. Use PNG, JPEG, BMP or TIFF.");
        var length = new FileInfo(path).Length;
        if (length == 0) throw new ReconstructionException("The file is empty.");
        if (length > MaxFileBytes) throw new ReconstructionException($"The file is larger than {MaxFileBytes / (1024 * 1024)} MB.");

        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ReconstructionException("The file could not be read: " + ex.Message, ex); }

        try
        {
            using (var header = new MemoryStream(bytes)) SafeBitmap.CheckSize(header);
            using var ms = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            var upright = SafeBitmap.Upright(frame, ExifOrientation.Read(bytes));
            if ((long)frame.PixelWidth * frame.PixelHeight > ImageOps.MaxPixels)
                throw new ReconstructionException($"The image is too large ({frame.PixelWidth} x {frame.PixelHeight}). The limit is {ImageOps.MaxPixels / 1_000_000} megapixels.");
            var converted = new FormatConvertedBitmap(upright, PixelFormats.Bgra32, null, 0);
            var stride = converted.PixelWidth * 4;
            var pixels = new byte[stride * converted.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);

            // 72/96 dpi is what most cameras and screenshots report when they do not know: treat it as unknown.
            var reported = frame.DpiX;
            var known = reported > 96.5 && reported <= 1200;
            return new ImportedImage(new RawImage(converted.PixelWidth, converted.PixelHeight, pixels), known ? Math.Round(reported) : 300, !known,
                Path.GetFileName(path), decoder.CodecInfo?.FriendlyName ?? ext.TrimStart('.').ToUpperInvariant());
        }
        catch (ReconstructionException) { throw; }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException or OutOfMemoryException)
        {
            throw new ReconstructionException("This file could not be read as an image. It may be damaged or use an unsupported format.", ex);
        }
    }
}
