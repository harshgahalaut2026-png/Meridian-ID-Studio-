using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Desktop.Helpers;
using Meridian.Desktop.ViewModels;
using Serilog;

namespace Meridian.Desktop.Views.Controls;

/// <summary>
/// Interactive card canvas. Renders the active side of the design with DrawingContext (so what is drawn here is the
/// same drawing code that print/PDF export will reuse later) and turns mouse/keyboard input into DesignEditor calls.
/// Note: Meridian.Core.Design.Geometry is always fully qualified here because System.Windows.Media also has a Geometry type.
/// </summary>
public sealed class DesignCanvas : FrameworkElement
{
    private enum DragMode { None, Move, Resize, Rotate, Marquee, Pan }

    private const double HandleSizePx = 8;
    private const double HandleHitPx = 8;

    private DesignerViewModel? _vm;
    private DragMode _drag;
    private IDisposable? _batch;
    private Point _dragStartPx;
    private (double X, double Y) _dragStartMm;
    private RectD _startUnion;
    private List<RectD> _otherRects = new();
    private double _appliedDx, _appliedDy;
    private DesignElement? _orig;
    private bool _dragStarted;
    private Guid? _clickSelect;   // locked object under the pointer: selected only if the press was a click, not a box drag
    private ResizeHandle _handle;
    private Rect? _marquee;
    private bool _marqueeAdditive;
    private readonly List<GuideLine> _guides = new();
    private Point _panStart;
    private double _panH, _panV;
    private ScrollViewer? _scroll;

    private readonly Dictionary<string, SolidColorBrush> _brushes = new();
    private readonly Dictionary<string, BitmapSource?> _images = new();
    private readonly Dictionary<string, BitmapSource?> _barcodeCache = new();

    public DesignCanvas()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Loaded += (_, _) => Attach(DataContext as DesignerViewModel);
        Unloaded += (_, _) => Detach();
    }

    private double Ppm => 96.0 / 25.4 * (_vm?.Zoom ?? 1.0);
    private static double PadPx => DesignerViewModel.CanvasMarginPx;

    private void Attach(DesignerViewModel? vm)
    {
        Detach();
        _vm = vm;
        if (vm is null) return;
        vm.RedrawRequested += OnRedraw;
        _scroll = FindParentScrollViewer();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void Detach()
    {
        if (_vm is not null) _vm.RedrawRequested -= OnRedraw;
        _vm = null;
    }

    private ScrollViewer? FindParentScrollViewer()
    {
        DependencyObject? p = this;
        while (p is not null && p is not ScrollViewer) p = VisualTreeHelper.GetParent(p);
        return p as ScrollViewer;
    }

    private void OnRedraw(bool layoutChanged)
    {
        if (layoutChanged) InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_vm is null) return new Size(200, 200);
        var s = _vm.Editor.Design.Size;
        return new Size(s.WidthMm * Ppm + 2 * PadPx, s.HeightMm * Ppm + 2 * PadPx);
    }

    // ---------- coordinate helpers ----------
    private Point CardOrigin => new(PadPx, PadPx);
    private (double X, double Y) ToMm(Point p) => ((p.X - PadPx) / Ppm, (p.Y - PadPx) / Ppm);
    private Point ToPx(double xMm, double yMm) => new(PadPx + xMm * Ppm, PadPx + yMm * Ppm);

    private SolidColorBrush AccentBrush => TryFindResource("AccentBrush") as SolidColorBrush ?? Brushes.DodgerBlue;

    private SolidColorBrush GetBrush(string? hex, SolidColorBrush fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        if (_brushes.TryGetValue(hex, out var cached)) return cached;
        SolidColorBrush brush;
        try
        {
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
        }
        catch (FormatException)
        {
            brush = fallback;
        }
        _brushes[hex] = brush;
        return brush;
    }

    // ---------- rulers ----------
    private static readonly double[] NiceSteps = { 0.5, 1, 2, 5, 10, 20, 50, 100, 200, 500 };

    private static double NiceStep(double minMm) => NiceSteps.FirstOrDefault(s => s >= minMm) is var v && v > 0 ? v : NiceSteps[^1];

    /// <summary>Millimetre rulers in the margin above and to the left of the card, with marks for the selected object.</summary>
    private void DrawRulers(DrawingContext dc, Rect card, double ppm, CardSize size)
    {
        const double band = 18;
        var fill = new SolidColorBrush(Color.FromArgb(235, 238, 238, 238));
        var line = new Pen(new SolidColorBrush(Color.FromRgb(120, 120, 120)), 1);
        var text = new SolidColorBrush(Color.FromRgb(70, 70, 70));
        var typeface = new Typeface("Segoe UI");
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var minor = NiceStep(6 / ppm);
        var labelEvery = Math.Max(1, (int)Math.Ceiling(46 / (minor * ppm)));

        dc.DrawRectangle(fill, null, new Rect(card.X, card.Y - band - 2, card.Width, band));
        dc.DrawRectangle(fill, null, new Rect(card.X - band - 2, card.Y, band, card.Height));

        var index = 0;
        for (var mm = 0.0; mm <= size.WidthMm + 1e-6; mm += minor, index++)
        {
            var x = card.X + mm * ppm;
            var major = index % labelEvery == 0;
            dc.DrawLine(line, new Point(x, card.Y - 2), new Point(x, card.Y - 2 - (major ? 9 : 4)));
            if (major)
                dc.DrawText(new FormattedText(mm.ToString("0.#", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 9, text, pixelsPerDip),
                    new Point(x + 2, card.Y - band - 1));
        }
        index = 0;
        for (var mm = 0.0; mm <= size.HeightMm + 1e-6; mm += minor, index++)
        {
            var y = card.Y + mm * ppm;
            var major = index % labelEvery == 0;
            dc.DrawLine(line, new Point(card.X - 2, y), new Point(card.X - 2 - (major ? 9 : 4), y));
            if (major)
                dc.DrawText(new FormattedText(mm.ToString("0.#", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 9, text, pixelsPerDip),
                    new Point(card.X - band - 1, y + 1));
        }

        // extent of the selected object on both rulers
        if (_vm?.SelectedElement is { } sel)
        {
            var mark = new SolidColorBrush(Color.FromArgb(150, 0, 120, 215));
            dc.DrawRectangle(mark, null, new Rect(card.X + sel.X * ppm, card.Y - band - 2, Math.Max(1, sel.Width * ppm), 3));
            dc.DrawRectangle(mark, null, new Rect(card.X - band - 2, card.Y + sel.Y * ppm, 3, Math.Max(1, sel.Height * ppm)));
        }
    }

    // ---------- rendering ----------
    // A guide being dragged: from a ruler (Index -1) or an existing one.
    private (bool Vertical, int Index, double Mm)? _guideDrag;

    private bool TryBeginGuideDrag(Point px)
    {
        if (_vm is null || !_vm.ShowRulers) return false;
        var mm = ToMm(px);
        var surface = _vm.Editor.ActiveSurface;
        var tolerance = 3.0 / Ppm;
        var v = surface.VerticalGuidesMm.FindIndex(g => Math.Abs(g - mm.X) <= tolerance);
        var h = surface.HorizontalGuidesMm.FindIndex(g => Math.Abs(g - mm.Y) <= tolerance);
        if (px.Y < PadPx && px.X >= PadPx) _guideDrag = v >= 0 ? (true, v, mm.X) : (false, -1, mm.Y);   // top ruler
        else if (px.X < PadPx && px.Y >= PadPx) _guideDrag = h >= 0 ? (false, h, mm.Y) : (true, -1, mm.X);   // left ruler
        // Inside the card, objects and their handles win over a guide lying under them.
        else if (_vm.Editor.HitTest(mm.X, mm.Y) is { Locked: false }) return false;
        else if (SingleSelected() is { Locked: false } s && (HitRotateHandle(px, s) || HitResizeHandle(px, s, out _))) return false;
        else if (v >= 0) _guideDrag = (true, v, mm.X);
        else if (h >= 0) _guideDrag = (false, h, mm.Y);
        else return false;
        CaptureMouse();
        return true;
    }

    private void DrawGuides(DrawingContext dc, DesignSurface surface, Rect card, double ppm)
    {
        var pen = new Pen(Brushes.DeepSkyBlue, 1);
        for (var i = 0; i < surface.VerticalGuidesMm.Count; i++)
            if (_guideDrag is not { Vertical: true } d || d.Index != i) Line(true, surface.VerticalGuidesMm[i]);
        for (var i = 0; i < surface.HorizontalGuidesMm.Count; i++)
            if (_guideDrag is not { Vertical: false } d || d.Index != i) Line(false, surface.HorizontalGuidesMm[i]);
        if (_guideDrag is { } drag) Line(drag.Vertical, drag.Mm);

        void Line(bool vertical, double mm)
        {
            var at = PadPx + mm * ppm;
            if (vertical) dc.DrawLine(pen, new Point(at, card.Y), new Point(at, card.Bottom));
            else dc.DrawLine(pen, new Point(card.X, at), new Point(card.Right, at));
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // receive mouse input everywhere
        if (_vm is null) return;

        var ed = _vm.Editor;
        var ppm = Ppm;
        var size = ed.Design.Size;
        var surface = ed.ActiveSurface;
        var card = new Rect(PadPx, PadPx, size.WidthMm * ppm, size.HeightMm * ppm);

        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(45, 0, 0, 0)), null, new Rect(card.X + 3, card.Y + 4, card.Width, card.Height));
        dc.DrawRectangle(GetBrush(surface.BackgroundColorHex, Brushes.White), new Pen(new SolidColorBrush(Color.FromRgb(150, 150, 150)), 1), card);

        if (_vm.ShowRulers) DrawRulers(dc, card, ppm, size);

        dc.PushClip(new RectangleGeometry(card));
        if (_vm.ShowGrid && _vm.GridMm * ppm >= 4)
        {
            var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(55, 110, 110, 110)), 1);
            var step = _vm.GridMm * ppm;
            for (var x = card.X + step; x < card.Right - 0.5; x += step) dc.DrawLine(gridPen, new Point(x, card.Y), new Point(x, card.Bottom));
            for (var y = card.Y + step; y < card.Bottom - 0.5; y += step) dc.DrawLine(gridPen, new Point(card.X, y), new Point(card.Right, y));
        }
        foreach (var el in _vm.DisplaySurface.Elements)   // the bound copy when "show record" is on; the same geometry as the editable surface
            if (el.Visible) DrawElement(dc, el, ppm);
        if (_vm.ShowRulers) DrawGuides(dc, surface, card, ppm);
        dc.Pop();

        DrawOverlays(dc, ed, surface, card, ppm);
    }

    private void DrawElement(DrawingContext dc, DesignElement el, double ppm)
    {
        var origin = CardOrigin;
        var rect = new Rect(origin.X + el.X * ppm, origin.Y + el.Y * ppm, el.Width * ppm, el.Height * ppm);
        var rotated = Math.Abs(el.RotationDeg) > 0.001;
        if (rotated) dc.PushTransform(new RotateTransform(el.RotationDeg, rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
        var translucent = el.Opacity < 0.999;
        if (translucent) dc.PushOpacity(Math.Clamp(el.Opacity, 0, 1));

        switch (el)
        {
            case TextElement t: DrawText(dc, t, rect, ppm); break;
            case ShapeElement s: DrawShape(dc, s, rect, ppm); break;
            case ImageElement i: DrawImage(dc, i, rect, ppm); break;
            case BarcodeElement b: DrawBarcode(dc, b, rect); break;
        }

        if (translucent) dc.Pop();
        if (rotated) dc.Pop();
    }

    private void DrawText(DrawingContext dc, TextElement t, Rect rect, double ppm) =>
        Meridian.Desktop.Rendering.TextPainter.Draw(dc, t, rect, ppm, hex => GetBrush(hex, Brushes.Black), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void DrawShape(DrawingContext dc, ShapeElement s, Rect rect, double ppm)
    {
        var pen = s.StrokeWidthMm > 0 ? new Pen(GetBrush(s.StrokeColorHex, Brushes.Black), Math.Max(0.5, s.StrokeWidthMm * ppm)) : null;
        var fill = string.IsNullOrWhiteSpace(s.FillColorHex) ? null : GetBrush(s.FillColorHex, Brushes.Transparent);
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

    private BitmapSource? LoadImage(string? path, bool downscale)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var key = (downscale ? "s|" : "f|") + path;
        if (_images.TryGetValue(key, out var cached)) return cached;
        if (_images.Count > 40) _images.Clear();   // bound images change with every record; do not keep them all
        BitmapSource? result = null;
        try
        {
            if (File.Exists(path))
            {
                result = Meridian.Desktop.Helpers.SafeBitmap.Load(path, downscale);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Cannot load image {Path}", path);
        }
        _images[key] = result;
        return result;
    }

    private void DrawImage(DrawingContext dc, ImageElement img, Rect rect, double ppm)
    {
        var bmp = LoadImage(img.AssetPath, img.Fit != ImageFit.None);
        if (bmp is null)
        {
            DrawNote(dc, rect, string.IsNullOrWhiteSpace(img.AssetPath) ? "No image" : "Missing image: " + Path.GetFileName(img.AssetPath), Brushes.Firebrick);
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
                var sx = rect.Width / sw;
                var sy = rect.Height / sh;
                var scale = img.Fit == ImageFit.Fit ? Math.Min(sx, sy) : Math.Max(sx, sy);
                dest = Centered(rect, sw * scale, sh * scale);
                break;
            }
            case ImageFit.None:
            {
                var dpi = source.DpiX > 0 ? source.DpiX : 96.0;
                var pxPerImagePx = 25.4 / dpi * ppm;
                dest = Centered(rect, sw * pxPerImagePx, sh * pxPerImagePx);
                break;
            }
            default:
                dest = rect;
                break;
        }

        dc.PushClip(new RectangleGeometry(rect));
        dc.DrawImage(source, dest);
        dc.Pop();

        if (img.BorderWidthMm > 0 && !string.IsNullOrWhiteSpace(img.BorderColorHex))
            dc.DrawRectangle(null, new Pen(GetBrush(img.BorderColorHex, Brushes.Black), Math.Max(0.5, img.BorderWidthMm * ppm)), rect);
    }

    private static Rect Centered(Rect outer, double w, double h) =>
        new(outer.X + (outer.Width - w) / 2, outer.Y + (outer.Height - h) / 2, w, h);

    private void DrawBarcode(DrawingContext dc, BarcodeElement b, Rect rect)
    {
        var square = b.Symbology is BarcodeSymbology.Qr or BarcodeSymbology.DataMatrix or BarcodeSymbology.Aztec;
        var showText = b.ShowText && !square && b.Symbology != BarcodeSymbology.Pdf417;
        var textH = showText ? rect.Height * 0.2 : 0;
        var codeArea = new Rect(rect.X, rect.Y, rect.Width, Math.Max(1, rect.Height - textH));
        var dest = square ? Centered(codeArea, Math.Min(codeArea.Width, codeArea.Height), Math.Min(codeArea.Width, codeArea.Height)) : codeArea;

        var wPx = Math.Clamp((int)Math.Round(dest.Width), 16, 2000);
        var hPx = Math.Clamp((int)Math.Round(dest.Height), 16, 2000);
        var key = $"{b.Symbology}|{b.ErrorCorrection}|{wPx}x{hPx}|{b.ForegroundHex}|{b.BackgroundHex}|{b.Content}";
        if (!_barcodeCache.TryGetValue(key, out var image))
        {
            try
            {
                image = BitmapConversion.ToBitmapSource(BarcodeColors.Apply(
                    _vm!.Barcodes.Generate(new BarcodeRequest(b.Content, b.Symbology, wPx, hPx, 4, b.ErrorCorrection)), b.ForegroundHex, b.BackgroundHex));
            }
            catch (BarcodeException)
            {
                image = null;
            }
            if (_barcodeCache.Count > 80) _barcodeCache.Clear();
            _barcodeCache[key] = image;
        }

        if (image is null)
        {
            DrawNote(dc, rect, string.IsNullOrEmpty(b.Content) ? "Barcode: enter a value" : $"Invalid value for {b.Symbology}", Brushes.Firebrick);
            return;
        }

        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.NearestNeighbor);
        using (var gc = group.Open()) gc.DrawImage(image, dest);
        dc.DrawDrawing(group);

        if (showText && textH > 3)
        {
            var ft = new FormattedText(b.Content, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Consolas"),
                Math.Max(6, textH * 0.8), GetBrush(b.ForegroundHex, Brushes.Black), VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, rect.Width), TextAlignment = TextAlignment.Center, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
            };
            dc.DrawText(ft, new Point(rect.X, rect.Bottom - textH + Math.Max(0, (textH - ft.Height) / 2)));
        }
    }

    private void DrawNote(DrawingContext dc, Rect rect, string text, Brush brush)
    {
        dc.DrawRectangle(null, new Pen(brush, 1) { DashStyle = DashStyles.Dash }, rect);
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"),
            Math.Clamp(rect.Height * 0.2, 8, 13), brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(1, rect.Width - 4), TextAlignment = TextAlignment.Center, MaxLineCount = 3
        };
        dc.DrawText(ft, new Point(rect.X + 2, rect.Y + Math.Max(0, (rect.Height - ft.Height) / 2)));
    }

    // ---------- overlays ----------
    private void DrawOverlays(DrawingContext dc, DesignEditor ed, DesignSurface surface, Rect card, double ppm)
    {
        var accent = AccentBrush;
        var redPen = new Pen(Brushes.Red, 1.2) { DashStyle = DashStyles.Dash };
        foreach (var el in surface.Elements)
            if (_vm!.OverflowIds.Contains(el.Id)) DrawOutline(dc, el, redPen);

        var selected = surface.Elements.Where(e => ed.Selection.Contains(e.Id)).ToList();
        var selPen = new Pen(accent, 1.5);
        var lockedPen = new Pen(Brushes.Gray, 1.5) { DashStyle = DashStyles.Dot };
        foreach (var el in selected) DrawOutline(dc, el, el.Locked ? lockedPen : selPen);

        if (selected.Count == 1 && !selected[0].Locked) DrawHandles(dc, selected[0], accent);

        var guidePen = new Pen(Brushes.Magenta, 1);
        foreach (var g in _guides)
        {
            if (g.Vertical)
            {
                var x = card.X + g.PositionMm * ppm;
                dc.DrawLine(guidePen, new Point(x, card.Y - 8), new Point(x, card.Bottom + 8));
            }
            else
            {
                var y = card.Y + g.PositionMm * ppm;
                dc.DrawLine(guidePen, new Point(card.X - 8, y), new Point(card.Right + 8, y));
            }
        }

        if (_marquee is { } m)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(35, accent.Color.R, accent.Color.G, accent.Color.B)),
                new Pen(accent, 1) { DashStyle = DashStyles.Dash }, m);
    }

    private void DrawOutline(DrawingContext dc, DesignElement el, Pen pen)
    {
        var corners = new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }
            .Select(c =>
            {
                var w = Transforms.LocalToWorld(el, c.Item1 * el.Width / 2, c.Item2 * el.Height / 2);
                return ToPx(w.X, w.Y);
            }).ToArray();
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(corners[0], false, true);
            ctx.PolyLineTo(new[] { corners[1], corners[2], corners[3] }, true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private void DrawHandles(DrawingContext dc, DesignElement el, SolidColorBrush accent)
    {
        var pen = new Pen(accent, 1.5);
        foreach (var h in Enum.GetValues<ResizeHandle>())
        {
            var p = HandlePx(el, h);
            dc.DrawRectangle(Brushes.White, pen, new Rect(p.X - HandleSizePx / 2, p.Y - HandleSizePx / 2, HandleSizePx, HandleSizePx));
        }
        var top = HandlePx(el, ResizeHandle.Top);
        var rot = RotatePx(el);
        dc.DrawLine(pen, top, rot);
        dc.DrawEllipse(Brushes.White, pen, rot, 5, 5);
    }

    private Point HandlePx(DesignElement el, ResizeHandle h)
    {
        var p = Transforms.HandlePosition(el, h);
        return ToPx(p.X, p.Y);
    }

    private Point RotatePx(DesignElement el)
    {
        var p = Transforms.RotateHandlePosition(el);
        return ToPx(p.X, p.Y);
    }

    // ---------- hit testing ----------
    private bool HitRotateHandle(Point px, DesignElement el) => (px - RotatePx(el)).Length <= HandleHitPx;

    private bool HitResizeHandle(Point px, DesignElement el, out ResizeHandle handle)
    {
        foreach (var h in Enum.GetValues<ResizeHandle>())
        {
            if ((px - HandlePx(el, h)).Length <= HandleHitPx)
            {
                handle = h;
                return true;
            }
        }
        handle = default;
        return false;
    }

    private DesignElement? SingleSelected()
    {
        var ed = _vm!.Editor;
        if (ed.Selection.Count != 1) return null;
        var id = ed.Selection.First();
        return ed.ActiveSurface.Elements.FirstOrDefault(e => e.Id == id);
    }

    private static bool IsCorner(ResizeHandle h) => h is ResizeHandle.TopLeft or ResizeHandle.TopRight or ResizeHandle.BottomLeft or ResizeHandle.BottomRight;

    private static Cursor CursorFor(ResizeHandle h) => h switch
    {
        ResizeHandle.Top or ResizeHandle.Bottom => Cursors.SizeNS,
        ResizeHandle.Left or ResizeHandle.Right => Cursors.SizeWE,
        ResizeHandle.TopLeft or ResizeHandle.BottomRight => Cursors.SizeNWSE,
        _ => Cursors.SizeNESW
    };

    // ---------- mouse ----------
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_vm is null) return;
        Focus();

        var px = e.GetPosition(this);
        if (TryBeginGuideDrag(px)) { InvalidateVisual(); e.Handled = true; return; }
        var mm = ToMm(px);
        var ed = _vm.Editor;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        var single = SingleSelected();
        if (single is not null && !single.Locked)
        {
            if (HitRotateHandle(px, single)) { BeginDrag(DragMode.Rotate, px, mm, single); return; }
            if (HitResizeHandle(px, single, out var handle)) { _handle = handle; BeginDrag(DragMode.Resize, px, mm, single); return; }
        }

        var hit = ed.HitTest(mm.X, mm.Y);
        // A locked object (typically a full-card background) cannot be dragged, so dragging over it draws a selection box.
        _clickSelect = hit is { Locked: true, GroupId: null } && !shift && !ctrl ? hit.Id : null;
        if (hit is not null && _clickSelect is null)
        {
            if (shift || ctrl)
            {
                if (ed.Selection.Contains(hit.Id)) ed.Select(ed.Selection.Where(id => id != hit.Id).ToList());
                else ed.Select(new[] { hit.Id }, additive: true);
                return;
            }
            if (!ed.Selection.Contains(hit.Id)) ed.Select(new[] { hit.Id });
            BeginMove(px, mm);
            return;
        }

        if (!shift && !ctrl) ed.ClearSelection();
        _drag = DragMode.Marquee;
        _marqueeAdditive = shift || ctrl;
        _dragStartPx = px;
        _marquee = new Rect(px, px);
        CaptureMouse();
    }

    private void BeginDrag(DragMode mode, Point px, (double X, double Y) mm, DesignElement orig)
    {
        _drag = mode;
        _dragStarted = false;
        _orig = orig;
        _otherRects = _vm!.Editor.ActiveSurface.Elements
            .Where(el => el.Visible && el.Id != orig.Id)
            .Select(Meridian.Core.Design.Geometry.RotatedBounds).ToList();
        _dragStartPx = px;
        _dragStartMm = mm;
        _batch = _vm!.Editor.BeginBatch();
        CaptureMouse();
    }

    private void BeginMove(Point px, (double X, double Y) mm)
    {
        var ed = _vm!.Editor;
        var selected = ed.ActiveSurface.Elements.Where(el => ed.Selection.Contains(el.Id)).ToList();
        var union = Meridian.Core.Design.Geometry.UnionOf(selected.Select(Meridian.Core.Design.Geometry.RotatedBounds));
        _startUnion = union ?? new RectD(0, 0, 1, 1);
        _otherRects = ed.ActiveSurface.Elements
            .Where(el => el.Visible && !ed.Selection.Contains(el.Id))
            .Select(Meridian.Core.Design.Geometry.RotatedBounds).ToList();
        _appliedDx = _appliedDy = 0;
        _drag = DragMode.Move;
        _dragStarted = false;
        _dragStartPx = px;
        _dragStartMm = mm;
        _batch = ed.BeginBatch();
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_vm is null) return;
        var ed = _vm.Editor;
        var px = e.GetPosition(this);
        var mm = ToMm(px);
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (_guideDrag is { } guide)
        {
            _guideDrag = guide with { Mm = guide.Vertical ? mm.X : mm.Y };
            InvalidateVisual();
            return;
        }

        // A small jitter while clicking must not move, resize or snap anything.
        if (_drag is DragMode.Move or DragMode.Resize or DragMode.Rotate && !_dragStarted)
        {
            if ((px - _dragStartPx).Length < 3) return;
            _dragStarted = true;
        }

        switch (_drag)
        {
            case DragMode.None:
                UpdateCursor(px, mm);
                return;

            case DragMode.Move:
            {
                var dx = mm.X - _dragStartMm.X;
                var dy = mm.Y - _dragStartMm.Y;
                _guides.Clear();
                if (_vm.SnapEnabled && (Keyboard.Modifiers & ModifierKeys.Alt) == 0)
                {
                    var moving = new RectD(_startUnion.X + dx, _startUnion.Y + dy, _startUnion.Width, _startUnion.Height);
                    var snap = SnapEngine.Snap(moving, _otherRects, ed.Design.Size,
                        new SnapOptions(true, true, _vm.ShowGrid, _vm.GridMm, 6.0 / Ppm)
                        { GuidesX = ed.ActiveSurface.VerticalGuidesMm, GuidesY = ed.ActiveSurface.HorizontalGuidesMm });
                    dx += snap.Dx;
                    dy += snap.Dy;
                    _guides.AddRange(snap.Guides);
                }
                ed.Move(ed.Selection.ToList(), dx - _appliedDx, dy - _appliedDy);
                _appliedDx = dx;
                _appliedDy = dy;
                break;
            }

            case DragMode.Resize when _orig is not null:
            {
                var (wx, wy) = mm;
                var keepAspect = shift && IsCorner(_handle);
                _guides.Clear();
                if (_vm.SnapEnabled && !keepAspect && Math.Abs(_orig.RotationDeg) < 0.001 && (Keyboard.Modifiers & ModifierKeys.Alt) == 0)
                {
                    var snap = SnapEngine.SnapHandle(wx, wy, _handle, _otherRects, ed.Design.Size,
                        new SnapOptions(true, true, _vm.ShowGrid, _vm.GridMm, 6.0 / Ppm)
                        { GuidesX = ed.ActiveSurface.VerticalGuidesMm, GuidesY = ed.ActiveSurface.HorizontalGuidesMm });
                    wx += snap.Dx;
                    wy += snap.Dy;
                    _guides.AddRange(snap.Guides);
                }
                var r = Transforms.Resize(_orig, _handle, wx, wy, DesignEditor.MinElementMm, keepAspect);
                ed.SetBounds(_orig.Id, r.X, r.Y, r.Width, r.Height);
                break;
            }

            case DragMode.Rotate when _orig is not null:
                ed.SetRotation(new[] { _orig.Id }, Transforms.AngleFromPointer(_orig, mm.X, mm.Y, shift ? 15 : 0));
                break;

            case DragMode.Marquee:
                _marquee = new Rect(_dragStartPx, px);
                break;

            case DragMode.Pan when _scroll is not null:
            {
                var now = e.GetPosition(_scroll);
                _scroll.ScrollToHorizontalOffset(_panH - (now.X - _panStart.X));
                _scroll.ScrollToVerticalOffset(_panV - (now.Y - _panStart.Y));
                return;
            }
        }
        InvalidateVisual();
    }

    private void UpdateCursor(Point px, (double X, double Y) mm)
    {
        var single = SingleSelected();
        if (single is not null && !single.Locked)
        {
            if (HitRotateHandle(px, single)) { Cursor = Cursors.Hand; return; }
            if (HitResizeHandle(px, single, out var h)) { Cursor = CursorFor(h); return; }
        }
        var hit = _vm!.Editor.HitTest(mm.X, mm.Y);
        Cursor = hit is null ? Cursors.Arrow : (hit.Locked ? Cursors.No : Cursors.SizeAll);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_vm is not null && _guideDrag is { } guide)
        {
            _guideDrag = null;
            ReleaseMouseCapture();
            _vm.Editor.SetGuide(guide.Vertical, guide.Index, guide.Mm);
            InvalidateVisual();
            return;
        }
        if (_vm is null || _drag == DragMode.None) return;

        if (_drag == DragMode.Marquee && _marquee is { } m && (m.Width > 3 || m.Height > 3))
        {
            var a = ToMm(m.TopLeft);
            var b = ToMm(m.BottomRight);
            var area = new RectD(a.X, a.Y, b.X - a.X, b.Y - a.Y);
            var ids = _vm.Editor.ActiveSurface.Elements
                .Where(el => el.Visible && !el.Locked && Meridian.Core.Design.Geometry.RotatedBounds(el).Intersects(area))
                .Select(el => el.Id).ToList();
            _vm.Editor.Select(ids, _marqueeAdditive);
        }
        else if (_drag == DragMode.Marquee && _clickSelect is { } locked) _vm.Editor.Select(new[] { locked });
        _clickSelect = null;
        EndDrag();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Middle || _scroll is null) return;
        Focus();
        _drag = DragMode.Pan;
        _panStart = e.GetPosition(_scroll);
        _panH = _scroll.HorizontalOffset;
        _panV = _scroll.VerticalOffset;
        Cursor = Cursors.ScrollAll;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == MouseButton.Middle && _drag == DragMode.Pan) EndDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_guideDrag is not null) { _guideDrag = null; InvalidateVisual(); }
        if (_drag != DragMode.None) EndDrag();
    }

    private void EndDrag()
    {
        _batch?.Dispose();
        _batch = null;
        _drag = DragMode.None;
        _orig = null;
        _marquee = null;
        _guides.Clear();
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_vm is not null && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            _vm.ZoomBy(e.Delta > 0 ? 1.1 : 1 / 1.1);
            e.Handled = true;
            return;
        }
        base.OnMouseWheel(e);
    }

    // ---------- keyboard ----------
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (HandleShortcut(e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    /// <summary>Runs a designer keyboard shortcut. Returns false when the key is not one.</summary>
    public bool HandleShortcut(Key key, ModifierKeys modifiers)
    {
        if (_vm is null) return false;
        var ctrl = (modifiers & ModifierKeys.Control) != 0;
        var shift = (modifiers & ModifierKeys.Shift) != 0;
        var step = ctrl ? 0.1 : shift ? 5.0 : 1.0;
        var handled = true;

        switch (key)
        {
            case Key.Delete:
            case Key.Back: _vm.DeleteSelectedCommand.Execute(null); break;
            case Key.Escape: _vm.Editor.ClearSelection(); break;
            case Key.Left: _vm.Nudge(-step, 0); break;
            case Key.Right: _vm.Nudge(step, 0); break;
            case Key.Up: _vm.Nudge(0, -step); break;
            case Key.Down: _vm.Nudge(0, step); break;
            case Key.S when ctrl && shift: _vm.SaveAsCommand.Execute(null); break;
            case Key.S when ctrl: _vm.SaveCommand.Execute(null); break;
            case Key.O when ctrl: _vm.OpenProjectCommand.Execute(null); break;
            case Key.N when ctrl: _vm.NewProjectCommand.Execute(null); break;
            case Key.Z when ctrl && shift: _vm.RedoCommand.Execute(null); break;
            case Key.Z when ctrl: _vm.UndoCommand.Execute(null); break;
            case Key.Y when ctrl: _vm.RedoCommand.Execute(null); break;
            case Key.C when ctrl: _vm.CopyCommand.Execute(null); break;
            case Key.X when ctrl: _vm.CutSelectedCommand.Execute(null); break;
            case Key.V when ctrl: _vm.PasteCommand.Execute(null); break;
            case Key.D when ctrl: _vm.DuplicateCommand.Execute(null); break;
            case Key.A when ctrl: _vm.SelectAllCommand.Execute(null); break;
            case Key.G when ctrl && shift: _vm.UngroupCommand.Execute(null); break;
            case Key.G when ctrl: _vm.GroupCommand.Execute(null); break;
            case Key.L when ctrl && shift: _vm.UnlockSelectedCommand.Execute(null); break;
            case Key.L when ctrl: _vm.LockSelectedCommand.Execute(null); break;
            case Key.OemPlus when ctrl:
            case Key.Add when ctrl: _vm.ZoomInCommand.Execute(null); break;
            case Key.OemMinus when ctrl:
            case Key.Subtract when ctrl: _vm.ZoomOutCommand.Execute(null); break;
            case Key.D0 when ctrl:
            case Key.NumPad0 when ctrl: _vm.FitToScreenCommand.Execute(null); break;
            default: handled = false; break;
        }
        return handled;
    }
}
