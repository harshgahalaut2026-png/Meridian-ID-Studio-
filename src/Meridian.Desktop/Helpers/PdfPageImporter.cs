using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Meridian.Desktop.Helpers;

/// <summary>Turns one page of a PDF into a PNG file (using the PDF engine built into Windows) so it can be a card background.</summary>
public static class PdfPageImporter
{
    private const double Dpi = 600;
    private const double MaxSidePixels = 4000;

    public static async Task<int> PageCountAsync(string path)
    {
        var document = await OpenAsync(path);
        return (int)document.PageCount;
    }

    /// <param name="pageNumber">1-based.</param>
    public static async Task<string> RenderAsync(string path, int pageNumber, string outputDirectory)
    {
        var document = await OpenAsync(path);
        if (pageNumber < 1 || pageNumber > document.PageCount)
            throw new InvalidOperationException($"Choose a page from 1 to {document.PageCount}.");

        using var page = document.GetPage((uint)(pageNumber - 1));
        // page.Size is in 1/96 inch
        var scale = Math.Min(Dpi / 96.0, MaxSidePixels / Math.Max(page.Size.Width, page.Size.Height));
        var options = new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Round(page.Size.Width * scale),
            DestinationHeight = (uint)Math.Round(page.Size.Height * scale)
        };
        using var stream = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(stream, options);
        stream.Seek(0);

        Directory.CreateDirectory(outputDirectory);
        var target = Path.Combine(outputDirectory, $"pdf-{Guid.NewGuid():N}.png");
        using (var file = File.Create(target))
            await stream.AsStreamForRead().CopyToAsync(file);
        return target;
    }

    private static async Task<PdfDocument> OpenAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
            return await PdfDocument.LoadFromFileAsync(file);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("This PDF could not be opened (damaged or password-protected).", ex);
        }
    }
}
