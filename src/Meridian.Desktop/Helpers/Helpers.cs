using System.Data;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Meridian.Core.Barcode;

namespace Meridian.Desktop.Helpers;

public static class BitmapConversion
{
    public static BitmapSource ToBitmapSource(RawImage raw)
    {
        var bitmap = BitmapSource.Create(raw.Width, raw.Height, 96, 96, PixelFormats.Bgra32, null, raw.Bgra32, raw.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    public static RawImage LoadBgra(string path)
    {
        SafeBitmap.CheckSize(path);
        var decoder = BitmapDecoder.Create(new Uri(path, UriKind.Absolute), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var converted = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        return new RawImage(converted.PixelWidth, converted.PixelHeight, pixels);
    }

    public static BitmapSource FromBytes(byte[] data)
    {
        using var ms = new MemoryStream(data);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static void SavePng(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }
}

public static class DataTableBuilder
{
    /// <summary>Columns are named c0, c1, ... so odd header text cannot break WPF bindings; the real header goes in Caption.</summary>
    public static DataTable Build(IReadOnlyList<string> headers, IEnumerable<string[]> rows)
    {
        var table = new DataTable();
        for (var i = 0; i < headers.Count; i++)
            table.Columns.Add($"c{i}", typeof(string)).Caption = headers[i];
        foreach (var row in rows)
        {
            var values = new object[headers.Count];
            for (var i = 0; i < values.Length; i++) values[i] = i < row.Length ? row[i] : string.Empty;
            table.Rows.Add(values);
        }
        return table;
    }
}
