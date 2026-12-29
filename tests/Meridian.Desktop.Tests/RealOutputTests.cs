using System.Collections.Immutable;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Meridian.Core.Barcode;
using Meridian.Core.Batch;
using Meridian.Core.Design;
using Meridian.Core.Imaging;
using Meridian.Core.Models;
using Meridian.Core.Printing;
using Meridian.Core.Records;
using Meridian.Desktop.Rendering;
using Xunit;

namespace Meridian.Desktop.Tests;

/// <summary>Runs the real WPF renderer for 50 records and inspects the pixels of the files and sheets it produces.</summary>
public class RealOutputTests
{
    private const int Count = 50;
    private const int Dpi = 150;
    private static readonly (byte R, byte G, byte B) BackgroundColor = (30, 60, 120);

    private static (byte R, byte G, byte B) PhotoColor(int i) => ((byte)(i * 5), 200, (byte)(255 - i * 5));

    private static void SolidPng(string path, int width, int height, (byte R, byte G, byte B) c)
    {
        var bgra = new byte[width * height * 4];
        for (var p = 0; p < bgra.Length; p += 4) { bgra[p] = c.B; bgra[p + 1] = c.G; bgra[p + 2] = c.R; bgra[p + 3] = 255; }
        File.WriteAllBytes(path, PngEncoder.EncodeBgra(width, height, bgra));
    }

    private static RawImage ReadPng(string path)
    {
        using var stream = File.OpenRead(path);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bitmap.PixelWidth * 4 * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return new RawImage(bitmap.PixelWidth, bitmap.PixelHeight, pixels);
    }

    private static int Px(double mm) => (int)Math.Round(mm / 25.4 * Dpi);

    private static void AssertColor(RawImage image, double xMm, double yMm, (byte R, byte G, byte B) expected)
    {
        var p = (Px(yMm) * image.Width + Px(xMm)) * 4;
        Assert.InRange(image.Bgra32[p + 2], expected.R - 3, expected.R + 3);
        Assert.InRange(image.Bgra32[p + 1], expected.G - 3, expected.G + 3);
        Assert.InRange(image.Bgra32[p], expected.B - 3, expected.B + 3);
    }

    private static RawImage Crop(RawImage source, double xMm, double yMm, double widthMm, double heightMm)
    {
        int x = Px(xMm), y = Px(yMm), w = Px(widthMm), h = Px(heightMm);
        var pixels = new byte[w * h * 4];
        for (var row = 0; row < h; row++)
            Buffer.BlockCopy(source.Bgra32, ((y + row) * source.Width + x) * 4, pixels, row * w * 4, w * 4);
        return new RawImage(w, h, pixels);
    }

    private sealed class Recording : ISheetComposer
    {
        private readonly ISheetComposer _inner;
        public Recording(ISheetComposer inner) => _inner = inner;
        public List<int> Placed { get; } = new();

        public async Task<RawImage> ComposeAsync(SheetPage page, SheetGrid grid, SheetSettings s, Func<int, CardDesign> designFor, CancellationToken ct)
        {
            var image = await _inner.ComposeAsync(page, grid, s, designFor, ct);
            foreach (var placement in page.Placements)
            {
                var trim = grid.Trim(placement.Column, placement.Row);
                // centre of the photo box of this card on the finished sheet
                AssertColor(image, trim.X + 15, trim.Y + 22.5, PhotoColor(placement.RecordIndex));
                Placed.Add(placement.RecordIndex);
            }
            return image;
        }
    }

    [Fact]
    public async Task Fifty_records_produce_correct_cards_and_a_seven_page_sheet_pdf()
    {
        // MERIDIAN_VERIFY_OUT keeps the files so a person can open them (the CI workflow uploads that folder).
        var keep = Environment.GetEnvironmentVariable("MERIDIAN_VERIFY_OUT");
        var root = Path.Combine(string.IsNullOrWhiteSpace(keep) ? Path.GetTempPath() : Path.GetFullPath(keep), "run-" + Guid.NewGuid().ToString("N")[..8]);
        var photos = Path.Combine(root, "Photos");
        Directory.CreateDirectory(photos);
        SolidPng(Path.Combine(root, "background.png"), 856, 540, BackgroundColor);
        var rows = new string[Count][];
        for (var i = 0; i < Count; i++)
        {
            SolidPng(Path.Combine(photos, $"{i}.png"), 200, 250, PhotoColor(i));
            rows[i] = new[] { $"R{101 + i}", $"Student {101 + i}", $"Photos/{i}.png" };
        }
        var size = CardSize.Cr80;
        var design = new CardDesign
        {
            Size = size,
            Front = new DesignSurface
            {
                Elements = ImmutableList.Create<DesignElement>(
                    new ImageElement { AssetPath = Path.Combine(root, "background.png"), Fit = ImageFit.Fill, Width = size.WidthMm, Height = size.HeightMm },
                    new ImageElement { BoundField = "Photo", Fit = ImageFit.Fill, X = 5, Y = 10, Width = 20, Height = 25 },
                    new TextElement { BoundField = "Name", X = 30, Y = 10, Width = 50, Height = 8, ColorHex = "#FFFFFF" },
                    new BarcodeElement { BoundField = "Roll", Symbology = BarcodeSymbology.Qr, X = 60, Y = 30, Width = 20, Height = 20 })
            }
        };

        using var thread = new RenderThread();
        var (result, placed) = await thread.RunAsync(async () =>
        {
            var renderer = new WpfCardRenderer(new ZXingBarcodeService());
            var composer = new Recording(new WpfSheetComposer(new SheetRenderer(renderer)));
            var request = new BatchRequest
            {
                Design = design, Mapping = new ColumnMapping(), Table = new TabularData(new[] { "Roll", "Name", "Photo" }, rows),
                RecordIndices = Enumerable.Range(0, Count).ToList(), OutputRoot = root, ImageBaseDirectory = root,
                NameColumns = new[] { "Roll" }, Png = true, Sheets = true, Dpi = Dpi,
                Sheet = SheetPresets.Fit(size, 8, new SheetSettings { Dpi = Dpi })!
            };
            var run = await new BatchRunner(renderer, composer).RunAsync(request);
            return (run, composer.Placed);
        });

        Assert.Null(result.SheetError);
        Assert.Equal(Count, result.Succeeded);
        Assert.Equal(7, result.SheetPages);
        Assert.Equal(Enumerable.Range(0, Count), placed);
        var pdf = Encoding.Latin1.GetString(File.ReadAllBytes(Assert.Single(result.SheetFiles)));
        Assert.Contains("/Count 7", pdf);

        var decoder = new ZXingBarcodeService();
        var names = new HashSet<string>();
        for (var i = 0; i < Count; i++)
        {
            var card = ReadPng(Path.Combine(root, "Individual Cards", $"R{101 + i}.png"));
            Assert.InRange(card.Width, Px(size.WidthMm) - 1, Px(size.WidthMm) + 1);
            Assert.InRange(card.Height, Px(size.HeightMm) - 1, Px(size.HeightMm) + 1);
            AssertColor(card, 2, 2, BackgroundColor);
            AssertColor(card, 15, 22.5, PhotoColor(i));
            Assert.Equal($"R{101 + i}", decoder.Decode(Crop(card, 60, 30, 20, 20))?.Text);
            // no OCR: this proves the name area differs for every record, not what it says
            names.Add(Convert.ToBase64String(Crop(card, 30, 10, 50, 8).Bgra32));
        }
        Assert.Equal(Count, names.Count);
    }
}
