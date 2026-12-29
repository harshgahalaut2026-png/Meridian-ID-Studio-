using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Rendering;
using Meridian.Desktop.Helpers;

namespace Meridian.Desktop.Rendering;

/// <summary>
/// Draws card designs with WPF drawing primitives at a chosen resolution (not a screenshot of the editor): the pixel size comes
/// from the card's millimetre size and the dpi, and every object is positioned from its millimetre coordinates.
/// WPF drawing objects must be used on a thread with a dispatcher, so work is marshalled to the UI dispatcher at background
/// priority; the window stays responsive while a batch runs.
/// </summary>
public sealed class WpfCardRenderer : ICardImageRenderer
{
    /// <summary>Upper bound on decoded pixels held by the cache, so large photos cannot pile up in memory.</summary>
    private const long ImageCacheByteLimit = 192L * 1024 * 1024;
    private long _imageCacheBytes;

    private static Dispatcher GetRenderDispatcher() =>
        Application.Current?.Dispatcher
        ?? Dispatcher.FromThread(Thread.CurrentThread)
        ?? throw new CardRenderException("The rendering engine is not available.");

    private readonly IBarcodeService _barcodes;
    private readonly Dictionary<string, BitmapSource?> _imageCache = new(StringComparer.OrdinalIgnoreCase);

    public WpfCardRenderer(IBarcodeService barcodes) => _barcodes = barcodes;

    public async Task<byte[]> RenderPngAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default)
    {
        var dispatcher = GetRenderDispatcher();
        return await dispatcher.InvokeAsync(() => RenderPng(design, side, dpi, strict), DispatcherPriority.Background, ct).Task.ConfigureAwait(true);
    }

    public async Task<byte[]> RenderTransparentPngAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default)
    {
        var dispatcher = GetRenderDispatcher();
        return await dispatcher.InvokeAsync(() =>
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(RenderBitmap(design, side, dpi, strict, transparent: true)));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }, DispatcherPriority.Background, ct).Task.ConfigureAwait(true);
    }

    public async Task<byte[]> RenderJpegAsync(CardDesign design, CardSide side, int dpi, bool strict, int quality, CancellationToken ct = default)
    {
        var dispatcher = GetRenderDispatcher();
        return await dispatcher.InvokeAsync(() =>
        {
            var opaque = new FormatConvertedBitmap(RenderBitmap(design, side, dpi, strict), PixelFormats.Bgr32, null, 0);
            var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 1, 100) };
            encoder.Frames.Add(BitmapFrame.Create(opaque));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }, DispatcherPriority.Background, ct).Task.ConfigureAwait(true);
    }

    /// <summary>Premultiplied BGRA pixels of one side (opaque unless the background colour itself is translucent).</summary>
    public async Task<RawImage> RenderRawAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default)
    {
        var dispatcher = GetRenderDispatcher();
        return await dispatcher.InvokeAsync(() =>
        {
            var bmp = RenderBitmap(design, side, dpi, strict);
            var stride = bmp.PixelWidth * 4;
            var pixels = new byte[stride * bmp.PixelHeight];
            bmp.CopyPixels(pixels, stride, 0);
            return new RawImage(bmp.PixelWidth, bmp.PixelHeight, pixels);
        }, DispatcherPriority.Background, ct).Task.ConfigureAwait(true);
    }

    /// <summary>Renders and encodes on the calling (UI) thread.</summary>
    public byte[] RenderPng(CardDesign design, CardSide side, int dpi, bool strict)
    {
        var bitmap = RenderBitmap(design, side, dpi, strict);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Renders one side to a bitmap whose DPI metadata is the requested resolution. Must run on the UI thread.</summary>
    public BitmapSource RenderBitmap(CardDesign design, CardSide side, int dpi, bool strict) =>
        RenderBitmap(design, side, dpi, strict, transparent: false);

    /// <param name="transparent">When true the surface background colour is not painted (for transparent PNG).</param>
    public BitmapSource RenderBitmap(CardDesign design, CardSide side, int dpi, bool strict, bool transparent)
    {
        var (w, h) = CardRenderMath.Validate(design.Size, dpi);
        var ppm = CardRenderMath.PixelsPerMm(dpi);
        var surface = design.GetSurface(side);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var card = new Rect(0, 0, w, h);
            if (!transparent) dc.DrawRectangle(ToBrush(surface.BackgroundColorHex, Brushes.White), null, card);
            dc.PushClip(new RectangleGeometry(card));
            foreach (var element in surface.Elements)
                if (element.Visible) DrawElement(dc, element, ppm, strict);
            dc.Pop();
        }

        var target = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);

        // Copy the pixels into a bitmap that carries the real resolution so viewers and print dialogs know the physical size.
        var stride = w * 4;
        var pixels = new byte[stride * h];
        target.CopyPixels(pixels, stride, 0);
        var result = BitmapSource.Create(w, h, dpi, dpi, PixelFormats.Pbgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    // ---------- drawing ----------

    private void DrawElement(DrawingContext dc, DesignElement el, double ppm, bool strict)
    {
        var rect = new Rect(el.X * ppm, el.Y * ppm, el.Width * ppm, el.Height * ppm);
        var rotated = Math.Abs(el.RotationDeg) > 0.001;
        if (rotated) dc.PushTransform(new RotateTransform(el.RotationDeg, rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
        var translucent = el.Opacity < 0.999;
        if (translucent) dc.PushOpacity(Math.Clamp(el.Opacity, 0, 1));
        try
        {
            switch (el)
            {
                case TextElement t: DrawText(dc, t, rect, ppm); break;
                case ShapeElement s: DrawShape(dc, s, rect, ppm); break;
                case ImageElement i: DrawImage(dc, i, rect, ppm, strict); break;
                case BarcodeElement b: DrawBarcode(dc, b, rect, strict); break;
            }
        }
        finally
        {
            if (translucent) dc.Pop();
            if (rotated) dc.Pop();
        }
    }

    private static void DrawText(DrawingContext dc, TextElement t, Rect rect, double ppm) =>
        TextPainter.Draw(dc, t, rect, ppm, hex => ToBrush(hex, Brushes.Black), 1.0);

    private static void DrawShape(DrawingContext dc, ShapeElement s, Rect rect, double ppm)
    {
        var pen = s.StrokeWidthMm > 0 ? new Pen(ToBrush(s.StrokeColorHex, Brushes.Black), Math.Max(0.5, s.StrokeWidthMm * ppm)) : null;
        var fill = string.IsNullOrWhiteSpace(s.FillColorHex) ? null : ToBrush(s.FillColorHex, Brushes.Transparent);
        switch (s.Shape)
        {
            case ShapeKind.Rectangle:
            {
                var radius = Math.Max(0, s.CornerRadiusMm * ppm);
                dc.DrawRoundedRectangle(fill, pen, rect, radius, radius);
                break;
            }
            case ShapeKind.Ellipse:
                dc.DrawEllipse(fill, pen, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2), rect.Width / 2, rect.Height / 2);
                break;
            case ShapeKind.Line:
                if (pen is not null)
                {
                    var y = rect.Y + rect.Height / 2;
                    dc.DrawLine(pen, new Point(rect.X, y), new Point(rect.Right, y));
                }
                break;
        }
    }

    private void DrawImage(DrawingContext dc, ImageElement img, Rect rect, double ppm, bool strict)
    {
        if (string.IsNullOrWhiteSpace(img.AssetPath))
        {
            if (strict && !string.IsNullOrWhiteSpace(img.BoundField))
                throw new CardRenderException($"Image '{ElementLabel(img)}': this record has no image for field '{img.BoundField}'.");
            if (!strict) DrawNote(dc, rect, "No image", Brushes.Firebrick);
            return;   // an image placeholder without a file draws nothing in the exported card
        }

        var bmp = LoadImage(img.AssetPath, img.Fit != ImageFit.None, out var error);
        if (bmp is null)
        {
            var message = $"Image '{ElementLabel(img)}' could not be loaded ({Path.GetFileName(img.AssetPath)}): {error}";
            if (strict) throw new CardRenderException(message);
            DrawNote(dc, rect, "Missing image: " + Path.GetFileName(img.AssetPath), Brushes.Firebrick);
            return;
        }

        BitmapSource source = bmp;
        if (img.CropLeft > 0 || img.CropTop > 0 || img.CropRight > 0 || img.CropBottom > 0)
        {
            var x = (int)(bmp.PixelWidth * Math.Clamp(img.CropLeft, 0, 0.95));
            var y = (int)(bmp.PixelHeight * Math.Clamp(img.CropTop, 0, 0.95));
            var w = Math.Max(1, bmp.PixelWidth - x - (int)(bmp.PixelWidth * Math.Clamp(img.CropRight, 0, 0.95)));
            var h = Math.Max(1, bmp.PixelHeight - y - (int)(bmp.PixelHeight * Math.Clamp(img.CropBottom, 0, 0.95)));
            w = Math.Min(w, bmp.PixelWidth - x);
            h = Math.Min(h, bmp.PixelHeight - y);
            source = new CroppedBitmap(bmp, new Int32Rect(x, y, w, h));
        }

        double sw = source.PixelWidth, sh = source.PixelHeight;
        Rect dest;
        switch (img.Fit)
        {
            case ImageFit.Fit:
            case ImageFit.Fill:
            {
                var scale = img.Fit == ImageFit.Fit ? Math.Min(rect.Width / sw, rect.Height / sh) : Math.Max(rect.Width / sw, rect.Height / sh);
                dest = Centered(rect, sw * scale, sh * scale);
                break;
            }
            case ImageFit.None:
            {
                var dpi = source.DpiX > 0 ? source.DpiX : 96.0;
                var pxPerImagePx = CardRenderMath.MmPerInch / dpi * ppm;
                dest = Centered(rect, sw * pxPerImagePx, sh * pxPerImagePx);
                break;
            }
            default:
                dest = rect;
                break;
        }

        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.HighQuality);
        using (var gc = group.Open()) gc.DrawImage(source, dest);
        dc.PushClip(new RectangleGeometry(rect));
        dc.DrawDrawing(group);
        dc.Pop();

        if (img.BorderWidthMm > 0 && !string.IsNullOrWhiteSpace(img.BorderColorHex))
            dc.DrawRectangle(null, new Pen(ToBrush(img.BorderColorHex, Brushes.Black), Math.Max(0.5, img.BorderWidthMm * ppm)), rect);
    }

    private BitmapSource? LoadImage(string path, bool downscale, out string? error)
    {
        error = null;
        var key = (downscale ? "s|" : "f|") + path;
        if (_imageCache.TryGetValue(key, out var cached))
        {
            if (cached is null) error = "the file is missing or unreadable";
            return cached;
        }
        BitmapSource? result = null;
        try
        {
            if (!File.Exists(path)) error = "the file was not found";
            else result = SafeBitmap.Load(path, downscale);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException or UnauthorizedAccessException or FileFormatException)
        {
            error = ex.Message;
        }

        // Only successful loads are cached, so a file that appears later is picked up. The cache stays tiny because
        // batches with one photo per record would otherwise keep many large bitmaps in memory.
        if (result is not null)
        {
            var bytes = (long)result.PixelWidth * result.PixelHeight * 4;
            if (_imageCacheBytes + bytes > ImageCacheByteLimit) { _imageCache.Clear(); _imageCacheBytes = 0; }
            if (bytes <= ImageCacheByteLimit) { _imageCache[key] = result; _imageCacheBytes += bytes; }
        }
        return result;
    }

    private void DrawBarcode(DrawingContext dc, BarcodeElement b, Rect rect, bool strict)
    {
        if (strict)
        {
            var problem = BarcodeValidator.Validate(b.Symbology, b.Content) ?? BarcodeColors.ContrastProblem(b.ForegroundHex, b.BackgroundHex);
            if (problem is not null) throw new CardRenderException($"Barcode '{ElementLabel(b)}' ({b.Symbology}): {problem}");
        }

        var square = b.Symbology is BarcodeSymbology.Qr or BarcodeSymbology.DataMatrix or BarcodeSymbology.Aztec;
        var showText = b.ShowText && !square && b.Symbology != BarcodeSymbology.Pdf417;
        var textH = showText ? rect.Height * 0.2 : 0;
        var codeArea = new Rect(rect.X, rect.Y, rect.Width, Math.Max(1, rect.Height - textH));
        var dest = square ? Centered(codeArea, Math.Min(codeArea.Width, codeArea.Height), Math.Min(codeArea.Width, codeArea.Height)) : codeArea;

        var wPx = Math.Clamp((int)Math.Round(dest.Width), 16, 4096);
        var hPx = Math.Clamp((int)Math.Round(dest.Height), 16, 4096);

        BitmapSource? image = null;
        string? failure = null;
        if (!string.IsNullOrEmpty(b.Content))
        {
            try
            {
                var raw = BarcodeColors.Apply(_barcodes.Generate(new BarcodeRequest(b.Content, b.Symbology, wPx, hPx, 4, b.ErrorCorrection)), b.ForegroundHex, b.BackgroundHex);
                image = BitmapConversion.ToBitmapSource(raw);
            }
            catch (BarcodeException ex) { failure = ex.Message; }
        }

        if (image is null)
        {
            if (strict) throw new CardRenderException($"Barcode '{ElementLabel(b)}' ({b.Symbology}): {failure ?? "the value is empty."}");
            DrawNote(dc, rect, string.IsNullOrEmpty(b.Content) ? "Barcode: no value" : $"Invalid value for {b.Symbology}", Brushes.Firebrick);
            return;
        }

        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.NearestNeighbor);
        using (var gc = group.Open()) gc.DrawImage(image, dest);
        dc.DrawDrawing(group);

        if (showText && textH > 3)
        {
            var ft = new FormattedText(b.Content, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Consolas"),
                Math.Max(6, textH * 0.8), ToBrush(b.ForegroundHex, Brushes.Black), 1.0)
            {
                MaxTextWidth = Math.Max(1, rect.Width), TextAlignment = TextAlignment.Center, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
            };
            dc.DrawText(ft, new Point(rect.X, rect.Bottom - textH + Math.Max(0, (textH - ft.Height) / 2)));
        }
    }

    private static void DrawNote(DrawingContext dc, Rect rect, string text, Brush brush)
    {
        dc.DrawRectangle(null, new Pen(brush, 1) { DashStyle = DashStyles.Dash }, rect);
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"),
            Math.Clamp(rect.Height * 0.2, 8, 13), brush, 1.0)
        {
            MaxTextWidth = Math.Max(1, rect.Width - 4), TextAlignment = TextAlignment.Center, MaxLineCount = 3
        };
        dc.DrawText(ft, new Point(rect.X + 2, rect.Y + Math.Max(0, (rect.Height - ft.Height) / 2)));
    }

    private static Rect Centered(Rect outer, double w, double h) =>
        new(outer.X + (outer.Width - w) / 2, outer.Y + (outer.Height - h) / 2, w, h);

    private static string ElementLabel(DesignElement e) => string.IsNullOrWhiteSpace(e.Name) ? e.Kind : e.Name;

    private static Brush ToBrush(string? hex, Brush fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
        catch (FormatException)
        {
            return fallback;
        }
    }
}
