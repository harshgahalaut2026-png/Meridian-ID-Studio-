using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Pdf;
using Meridian.Core.Records;

namespace Meridian.Core.Rendering;

/// <param name="CombinePdf">PDF only: true writes all cards into ONE multi-page PDF, false writes one PDF per record.</param>
/// <param name="CombinedPdfName">File name stem of the combined PDF.</param>
/// <param name="JpegQuality">1-100.</param>
/// <param name="TransparentBackground">PNG and SVG only: leave the card background unpainted.</param>
public sealed record CardOutputOptions(
    string OutputDirectory,
    CardImageFormat Format = CardImageFormat.Png,
    int Dpi = 300,
    ExportSides Sides = ExportSides.Front,
    bool OverwriteExisting = false,
    int JpegQuality = 92,
    bool TransparentBackground = false,
    bool CombinePdf = true,
    string CombinedPdfName = "cards")
{
    /// <returns>A message when the combination of options cannot work, otherwise null.</returns>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(OutputDirectory)) return "Choose an output folder.";
        if (JpegQuality is < 1 or > 100) return "JPEG quality must be between 1 and 100.";
        if (Format == CardImageFormat.Jpeg && TransparentBackground) return "JPEG cannot be transparent. Choose PNG or SVG for a transparent background.";
        if (Format == CardImageFormat.Pdf && TransparentBackground) return "PDF pages are opaque. Choose PNG or SVG for a transparent background.";
        if (Dpi < CardRenderMath.MinDpi || Dpi > CardRenderMath.MaxDpi) return $"The resolution must be between {CardRenderMath.MinDpi} and {CardRenderMath.MaxDpi} dpi.";
        return null;
    }
}

/// <summary>
/// Writes finished cards as PNG, JPEG, SVG or PDF. A card either gets all of its output or none. For a combined PDF,
/// call <see cref="CompleteAsync"/> after the run (also after a cancellation, so the pages written so far form a valid file).
/// </summary>
public sealed class ExportCardSink : ICardSink, IDisposable
{
    private readonly ICardImageRenderer _renderer;
    private readonly CardOutputOptions _options;
    private readonly Func<int, string?> _nameForRecord;
    private readonly IBarcodeService? _barcodes;
    private readonly OutputNamer _namer;
    private readonly List<string> _written = new();
    private readonly List<string> _warnings = new();

    private PdfStreamWriter? _pdf;
    private string? _pdfTemp;
    private string? _pdfFinal;

    public ExportCardSink(ICardImageRenderer renderer, CardOutputOptions options, Func<int, string?> nameForRecord, IBarcodeService? barcodes = null)
    {
        var problem = options.Validate();
        if (problem is not null) throw new ArgumentException(problem, nameof(options));
        if (options.Format == CardImageFormat.Svg && barcodes is null) throw new ArgumentException("SVG export needs the barcode service.", nameof(barcodes));
        _renderer = renderer; _options = options; _nameForRecord = nameForRecord; _barcodes = barcodes;
        _namer = new OutputNamer(options.OutputDirectory, options.OverwriteExisting);
    }

    /// <summary>Files fully written so far (a combined PDF appears here after <see cref="CompleteAsync"/>).</summary>
    public IReadOnlyList<string> WrittenFiles => _written;

    /// <summary>Told the path of each temporary file before it is created.</summary>
    public Action<string>? TempCreated { get; set; }

    /// <summary>Notes about differences from the on-screen design (SVG only).</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    public async Task WriteAsync(BoundCard card, CancellationToken ct)
    {
        Directory.CreateDirectory(_options.OutputDirectory);
        var sides = PngCardSink.SidesFor(card.Design, _options.Sides);
        var fallback = $"card_{card.RecordIndex + 1:D4}";

        if (_options.Format == CardImageFormat.Pdf)
        {
            if (_options.CombinePdf) await AddToCombinedPdfAsync(card, sides, ct).ConfigureAwait(true);
            else await WriteSinglePdfAsync(card, sides, fallback, ct).ConfigureAwait(true);
            return;
        }

        var suffixes = sides.Count > 1 ? sides.Select(s => s == CardSide.Front ? "_front" : "_back").ToList() : new List<string> { string.Empty };
        var ext = CardImageFormats.Extension(_options.Format);
        var paths = _namer.Reserve(_nameForRecord(card.RecordIndex), suffixes, ext, fallback);
        await AtomicFileSet.WriteAsync(paths, i => RenderAsync(card.Design, sides[i], ct), _options.OverwriteExisting, ct, TempCreated).ConfigureAwait(true);
        _written.AddRange(paths);
    }

    /// <summary>A combined PDF is one file built in one run: cards from an earlier run cannot be added to it, so it cannot be resumed.</summary>
    public bool SupportsResume => !(_options.Format == CardImageFormat.Pdf && _options.CombinePdf);

    public string DescribeOutput(int recordIndex) =>
        $"{_options.Format}|{Path.GetFullPath(_options.OutputDirectory)}|{_options.Dpi}|{_options.Sides}|{_options.JpegQuality}|" +
        $"{_options.TransparentBackground}|{_options.CombinePdf}|{_nameForRecord(recordIndex)}";

    /// <summary>Finishes the combined PDF (no-op for other formats or when no page was written).</summary>
    /// <param name="incomplete">True when the run was cancelled or aborted. A partial PDF then never replaces an existing file.</param>
    public Task CompleteAsync(bool incomplete = false)
    {
        if (_pdf is null) return Task.CompletedTask;
        var pdf = _pdf; _pdf = null;
        try
        {
            if (pdf.PageCount > 0)
            {
                pdf.Finish();
                pdf.Dispose();
                if (incomplete)
                    _pdfFinal = new OutputNamer(_options.OutputDirectory).Reserve(_options.CombinedPdfName + " (incomplete)", new[] { string.Empty }, ".pdf", "cards")[0];
                File.Move(_pdfTemp!, _pdfFinal!, overwrite: _options.OverwriteExisting);
                _written.Add(_pdfFinal!);
            }
            else
            {
                pdf.Dispose();
                TryDelete(_pdfTemp!);
            }
        }
        catch
        {
            pdf.Dispose();
            TryDelete(_pdfTemp!);
            throw;
        }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_pdf is null) return;
        _pdf.Dispose();
        _pdf = null;
        if (_pdfTemp is not null) TryDelete(_pdfTemp);
    }

    // ---------- helpers ----------

    private async Task<byte[]> RenderAsync(CardDesign design, CardSide side, CancellationToken ct)
    {
        switch (_options.Format)
        {
            case CardImageFormat.Png:
                return _options.TransparentBackground
                    ? await _renderer.RenderTransparentPngAsync(design, side, _options.Dpi, strict: true, ct).ConfigureAwait(true)
                    : await _renderer.RenderPngAsync(design, side, _options.Dpi, strict: true, ct).ConfigureAwait(true);
            case CardImageFormat.Jpeg:
                return await _renderer.RenderJpegAsync(design, side, _options.Dpi, strict: true, _options.JpegQuality, ct).ConfigureAwait(true);
            case CardImageFormat.Svg:
                CardRenderMath.Validate(design.Size, _options.Dpi);
                var svg = SvgCardWriter.Write(design, side, _barcodes!, strict: true, _options.TransparentBackground);
                _warnings.AddRange(svg.Warnings.Where(w => !_warnings.Contains(w)));
                return new System.Text.UTF8Encoding(false).GetBytes(svg.Svg);
            default:
                throw new InvalidOperationException("PDF pages are written by the PDF paths.");
        }
    }

    private async Task<List<RawImage>> RenderRawSidesAsync(CardDesign design, IReadOnlyList<CardSide> sides, CancellationToken ct)
    {
        var images = new List<RawImage>(sides.Count);
        foreach (var side in sides)
        {
            ct.ThrowIfCancellationRequested();
            images.Add(await _renderer.RenderRawAsync(design, side, _options.Dpi, strict: true, ct).ConfigureAwait(true));
        }
        return images;
    }

    private async Task AddToCombinedPdfAsync(BoundCard card, IReadOnlyList<CardSide> sides, CancellationToken ct)
    {
        var images = await RenderRawSidesAsync(card.Design, sides, ct).ConfigureAwait(true);   // render everything first: all or nothing
        if (_pdf is null)
        {
            var path = _namer.Reserve(_options.CombinedPdfName, new[] { string.Empty }, ".pdf", "cards")[0];
            _pdfFinal = path;
            _pdfTemp = path + ".part";
            TempCreated?.Invoke(_pdfTemp);
            _pdf = new PdfStreamWriter(new FileStream(_pdfTemp, FileMode.Create, FileAccess.Write, FileShare.None), _options.CombinedPdfName);
        }
        foreach (var image in images)
            _pdf.AddBgraPage(card.Design.Size.WidthMm, card.Design.Size.HeightMm, image.Width, image.Height, image.Bgra32);
    }

    private async Task WriteSinglePdfAsync(BoundCard card, IReadOnlyList<CardSide> sides, string fallback, CancellationToken ct)
    {
        var images = await RenderRawSidesAsync(card.Design, sides, ct).ConfigureAwait(true);
        var path = _namer.Reserve(_nameForRecord(card.RecordIndex), new[] { string.Empty }, ".pdf", fallback)[0];
        var temp = path + ".part";
        TempCreated?.Invoke(temp);
        try
        {
            using (var pdf = new PdfStreamWriter(new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None), Path.GetFileNameWithoutExtension(path)))
            {
                foreach (var image in images)
                    pdf.AddBgraPage(card.Design.Size.WidthMm, card.Design.Size.HeightMm, image.Width, image.Height, image.Bgra32);
                pdf.Finish();
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        _written.Add(path);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
