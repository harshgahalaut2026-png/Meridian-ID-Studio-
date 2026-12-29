using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Meridian.Core.Design;
using Meridian.Core.Printing;

namespace Meridian.Desktop.Rendering;

/// <summary>
/// Composes one printed sheet: the cards at their millimetre positions (scaled, with bleed), crop marks and registration marks.
/// The page is drawn in device-independent units (1/96 inch) from millimetres, so printing it gives the real physical size.
/// WPF drawing must run on the UI thread.
/// </summary>
public sealed class SheetRenderer
{
    private const double DipPerMm = 96.0 / 25.4;
    private readonly WpfCardRenderer _cards;

    public SheetRenderer(WpfCardRenderer cards) => _cards = cards;

    /// <summary>Draws the sheet into a visual of the page size (in 1/96 inch). Used for printing and for the preview.</summary>
    /// <param name="designFor">Returns the finished (data-bound) design for a record index.</param>
    public DrawingVisual DrawSheet(SheetPage page, SheetGrid grid, SheetSettings s, Func<int, CardDesign> designFor, int cardDpi, bool strict)
    {
        var visual = new DrawingVisual();
        var scale = s.ScalePercent / 100.0;
        var renderDpi = Math.Clamp((int)Math.Round(cardDpi * scale), 72, 1200);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, grid.PageWidthMm * DipPerMm, grid.PageHeightMm * DipPerMm));
            var (offsetX, offsetY) = s.OffsetFor(page.Side);
            dc.PushTransform(new TranslateTransform(offsetX * DipPerMm, offsetY * DipPerMm));

            foreach (var placement in page.Placements)
            {
                var trim = grid.Trim(placement.Column, placement.Row);
                var design = BleedDesign.Expand(designFor(placement.RecordIndex), grid.BleedMm / scale);
                var bitmap = _cards.RenderBitmap(design, page.Side, renderDpi, strict);
                var dest = new Rect((trim.X - grid.BleedMm) * DipPerMm, (trim.Y - grid.BleedMm) * DipPerMm,
                    (trim.Width + 2 * grid.BleedMm) * DipPerMm, (trim.Height + 2 * grid.BleedMm) * DipPerMm);
                var group = new DrawingGroup();
                RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.HighQuality);
                using (var gc = group.Open()) gc.DrawImage(bitmap, dest);
                dc.DrawDrawing(group);
            }

            var pen = new Pen(Brushes.Black, Math.Max(0.35, 0.1 * DipPerMm));
            pen.Freeze();
            foreach (var line in SheetPlanner.CropMarkLines(grid, s))
                dc.DrawLine(pen, new Point(line.X1 * DipPerMm, line.Y1 * DipPerMm), new Point(line.X2 * DipPerMm, line.Y2 * DipPerMm));
            foreach (var m in SheetPlanner.RegistrationMarks(grid, s))
            {
                var c = new Point(m.CenterX * DipPerMm, m.CenterY * DipPerMm);
                var r = m.RadiusMm * DipPerMm;
                dc.DrawEllipse(null, pen, c, r, r);
                dc.DrawLine(pen, new Point(c.X - r * 1.6, c.Y), new Point(c.X + r * 1.6, c.Y));
                dc.DrawLine(pen, new Point(c.X, c.Y - r * 1.6), new Point(c.X, c.Y + r * 1.6));
            }
            dc.Pop();
        }
        return visual;
    }

    /// <summary>Rasterises a sheet at the given resolution (preview image and PDF page).</summary>
    public BitmapSource RenderBitmap(SheetPage page, SheetGrid grid, SheetSettings s, Func<int, CardDesign> designFor, int dpi, bool strict)
    {
        var visual = DrawSheet(page, grid, s, designFor, Math.Max(dpi, 72), strict);
        var (w, h) = SheetPlanner.SheetPixels(grid, dpi);
        if (w < 1 || h < 1 || (long)w * h > 150_000_000) throw new InvalidOperationException("The sheet is too large to render at this resolution. Choose a lower dpi.");

        // the visual is in 1/96-inch units, so render with the matching DPI to get exactly w x h pixels
        var target = new RenderTargetBitmap(w, h, dpi, dpi, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }
}

/// <summary>Lays a sheet document out page by page for <see cref="System.Windows.Controls.PrintDialog"/>; pages are drawn only when printed.</summary>
public sealed class SheetPaginator : System.Windows.Documents.DocumentPaginator
{
    private readonly SheetRenderer _renderer;
    private readonly IReadOnlyList<SheetPage> _pages;
    private readonly SheetGrid _grid;
    private readonly SheetSettings _settings;
    private readonly Func<int, CardDesign> _designFor;

    public SheetPaginator(SheetRenderer renderer, IReadOnlyList<SheetPage> pages, SheetGrid grid, SheetSettings settings, Func<int, CardDesign> designFor)
    {
        _renderer = renderer; _pages = pages; _grid = grid; _settings = settings; _designFor = designFor;
        PageSize = new Size(grid.PageWidthMm * 96.0 / 25.4, grid.PageHeightMm * 96.0 / 25.4);
    }

    public override bool IsPageCountValid => true;
    public override int PageCount => _pages.Count;
    public override Size PageSize { get; set; }
    public override System.Windows.Documents.IDocumentPaginatorSource? Source => null;

    public override System.Windows.Documents.DocumentPage GetPage(int pageNumber)
    {
        // strict: a card that cannot be drawn (missing image, invalid barcode) must stop the print job instead of printing an error marker
        var visual = _renderer.DrawSheet(_pages[pageNumber], _grid, _settings, _designFor, _settings.Dpi, strict: true);
        return new System.Windows.Documents.DocumentPage(visual, PageSize, new Rect(PageSize), new Rect(PageSize));
    }
}
