using Meridian.Core.Design;
using Meridian.Core.Records;

namespace Meridian.Core.Rendering;

public enum ExportSides
{
    Front,
    Back,
    /// <summary>The front, plus the back when it has at least one visible object (an empty back is not exported).</summary>
    FrontAndBack
}

public sealed record CardExportOptions(string OutputDirectory, int Dpi = 300, ExportSides Sides = ExportSides.Front, bool OverwriteExisting = false);

/// <summary>
/// Writes each finished card as PNG file(s) into a folder. Plugs into <see cref="BulkGenerator"/>. A card either gets all of its
/// files or none: when one side fails to render, files already written for that record are removed and the error is reported.
/// </summary>
public sealed class PngCardSink : ICardSink
{
    private readonly ICardImageRenderer _renderer;
    private readonly CardExportOptions _options;
    private readonly Func<int, string?> _nameForRecord;
    private readonly OutputNamer _namer;
    private readonly List<string> _written = new();

    /// <param name="nameForRecord">Returns the text to build a record's file name from (null or empty gives "card_0001" style names).</param>
    public PngCardSink(ICardImageRenderer renderer, CardExportOptions options, Func<int, string?> nameForRecord)
    {
        _renderer = renderer;
        _options = options;
        _nameForRecord = nameForRecord;
        _namer = new OutputNamer(options.OutputDirectory, options.OverwriteExisting);
    }

    public IReadOnlyList<string> WrittenFiles => _written;

    public async Task WriteAsync(BoundCard card, CancellationToken ct)
    {
        Directory.CreateDirectory(_options.OutputDirectory);
        var sides = SidesFor(card.Design, _options.Sides);
        var suffixes = sides.Count > 1 ? sides.Select(s => s == CardSide.Front ? "_front" : "_back").ToList() : new List<string> { string.Empty };
        var fallback = $"card_{card.RecordIndex + 1:D4}";
        var paths = _namer.Reserve(_nameForRecord(card.RecordIndex), suffixes, ".png", fallback);

        await AtomicFileSet.WriteAsync(
            paths, i => _renderer.RenderPngAsync(card.Design, sides[i], _options.Dpi, strict: true, ct), _options.OverwriteExisting, ct).ConfigureAwait(true);
        _written.AddRange(paths);
    }

    public string DescribeOutput(int recordIndex) =>
        $"png|{Path.GetFullPath(_options.OutputDirectory)}|{_options.Dpi}|{_options.Sides}|{_nameForRecord(recordIndex)}";

    internal static IReadOnlyList<CardSide> SidesFor(CardDesign design, ExportSides sides) => sides switch
    {
        ExportSides.Front => new[] { CardSide.Front },
        ExportSides.Back => new[] { CardSide.Back },
        _ => HasContent(design.Back) ? new[] { CardSide.Front, CardSide.Back } : new[] { CardSide.Front }
    };

    public static bool HasContent(DesignSurface surface) => surface.Elements.Any(e => e.Visible);

}
