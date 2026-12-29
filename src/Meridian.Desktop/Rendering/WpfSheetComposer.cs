using System.Windows.Media.Imaging;
using Meridian.Core.Barcode;
using Meridian.Core.Batch;
using Meridian.Core.Design;
using Meridian.Core.Printing;

namespace Meridian.Desktop.Rendering;

/// <summary>Sheet pages for bulk generation, drawn by the same <see cref="SheetRenderer"/> as the preview.</summary>
public sealed class WpfSheetComposer : ISheetComposer
{
    private readonly SheetRenderer _sheets;
    private int _pages;

    public WpfSheetComposer(SheetRenderer sheets) => _sheets = sheets;

    public Task<RawImage> ComposeAsync(SheetPage page, SheetGrid grid, SheetSettings settings, Func<int, CardDesign> designFor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var bitmap = _sheets.RenderBitmap(page, grid, settings, designFor, settings.Dpi, strict: true);
        var stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        var image = new RawImage(bitmap.PixelWidth, bitmap.PixelHeight, pixels);
        // RenderTargetBitmap holds unmanaged memory that the GC does not see; reclaim it during long runs.
        if (++_pages % 10 == 0) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        return Task.FromResult(image);
    }
}
