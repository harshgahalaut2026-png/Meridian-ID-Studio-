using Meridian.Core.Design;

namespace Meridian.Core.Printing;

public readonly record struct PaperSize(string Name, double WidthMm, double HeightMm)
{
    public static readonly PaperSize A3 = new("A3", 297, 420);
    public static readonly PaperSize A4 = new("A4", 210, 297);
    public static readonly PaperSize A5 = new("A5", 148, 210);
    public static readonly PaperSize Letter = new("Letter", 215.9, 279.4);
    public static readonly PaperSize Legal = new("Legal", 215.9, 355.6);
    public static readonly PaperSize Tabloid = new("Tabloid", 279.4, 431.8);

    public const double MinMm = 50;
    public const double MaxMm = 1500;

    public static IReadOnlyList<PaperSize> Standard { get; } = new[] { A4, A3, A5, Letter, Legal, Tabloid };

    public static PaperSize Custom(double widthMm, double heightMm) => new($"Custom {widthMm:0.#} x {heightMm:0.#} mm", widthMm, heightMm);

    public bool IsValid => WidthMm is >= MinMm and <= MaxMm && HeightMm is >= MinMm and <= MaxMm;

    public override string ToString() => $"{Name} ({WidthMm:0.#} x {HeightMm:0.#} mm)";
}

public enum PaperOrientation { Portrait, Landscape }

public enum DuplexMode { None, LongEdge, ShortEdge }

/// <summary>A sheet or layout that cannot be produced (card too big for the paper, invalid margins ...). The message is safe to show.</summary>
public sealed class SheetLayoutException : Exception
{
    public SheetLayoutException(string message) : base(message) { }
}

/// <summary>Everything the user can choose for printing cards on sheets. All lengths are millimetres.</summary>
public sealed record SheetSettings
{
    public PaperSize Paper { get; init; } = PaperSize.A4;
    public PaperOrientation Orientation { get; init; } = PaperOrientation.Portrait;
    public double MarginLeftMm { get; init; } = 10;
    public double MarginTopMm { get; init; } = 10;
    public double MarginRightMm { get; init; } = 10;
    public double MarginBottomMm { get; init; } = 10;
    /// <summary>Gap between neighbouring cards (between their bleed areas).</summary>
    public double SpacingXMm { get; init; } = 2;
    public double SpacingYMm { get; init; } = 2;
    /// <summary>Extra artwork printed around the trim edge so cutting tolerance does not leave white edges.</summary>
    public double BleedMm { get; init; }
    public bool CropMarks { get; init; }
    public bool RegistrationMarks { get; init; }
    public double CropMarkLengthMm { get; init; } = 3;
    /// <summary>Gap between the trim edge and the start of a crop mark (never less than the bleed).</summary>
    public double CropMarkOffsetMm { get; init; } = 1.5;
    /// <summary>Print size as a percentage of the real card size. 100 prints at the exact physical size.</summary>
    public double ScalePercent { get; init; } = 100;
    /// <summary>True: as many cards per sheet as fit. False: use <see cref="Columns"/> x <see cref="Rows"/>.</summary>
    public bool AutoArrange { get; init; } = true;
    public int Columns { get; init; } = 1;
    public int Rows { get; init; } = 1;
    /// <summary>Print the back of each card on the following sheet (arranged so it lines up with the front when printed double-sided).</summary>
    public bool PrintBacks { get; init; }
    public DuplexMode Duplex { get; init; } = DuplexMode.None;
    public int Dpi { get; init; } = 300;
    public int Copies { get; init; } = 1;

    public const double MaxOffsetMm = 10;
    /// <summary>Printer calibration: moves everything on a sheet. Positive X is right, positive Y is down.</summary>
    public double FrontOffsetXMm { get; init; }
    public double FrontOffsetYMm { get; init; }
    public double BackOffsetXMm { get; init; }
    public double BackOffsetYMm { get; init; }

    public (double X, double Y) OffsetFor(CardSide side) =>
        side == CardSide.Back ? (BackOffsetXMm, BackOffsetYMm) : (FrontOffsetXMm, FrontOffsetYMm);
}

public readonly record struct MmRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

public readonly record struct MmLine(double X1, double Y1, double X2, double Y2);

public readonly record struct RegistrationMark(double CenterX, double CenterY, double RadiusMm);

/// <summary>The computed arrangement of cards on one sheet.</summary>
public sealed record SheetGrid(
    double PageWidthMm, double PageHeightMm, int Columns, int Rows,
    double TrimWidthMm, double TrimHeightMm, double BleedMm,
    IReadOnlyList<MmRect> TrimBoxes, IReadOnlyList<string> Warnings)
{
    public int CardsPerSheet => Columns * Rows;
    public double CellWidthMm => TrimWidthMm + 2 * BleedMm;
    public double CellHeightMm => TrimHeightMm + 2 * BleedMm;
    /// <summary>Trim box of the card in column <paramref name="col"/>, row <paramref name="row"/> (both 0-based).</summary>
    public MmRect Trim(int col, int row) => TrimBoxes[row * Columns + col];
}

public sealed record SheetPlacement(int Column, int Row, int RecordIndex);

public sealed record SheetPage(int PageNumber, CardSide Side, IReadOnlyList<SheetPlacement> Placements);

public static class SheetPlanner
{
    public const double MinScalePercent = 10;
    public const double MaxScalePercent = 400;

    /// <summary>Page size after applying the orientation (portrait is always the shorter side as width).</summary>
    public static (double Width, double Height) PageSize(PaperSize paper, PaperOrientation orientation)
    {
        var shortSide = Math.Min(paper.WidthMm, paper.HeightMm);
        var longSide = Math.Max(paper.WidthMm, paper.HeightMm);
        return orientation == PaperOrientation.Portrait ? (shortSide, longSide) : (longSide, shortSide);
    }

    /// <summary>Validates the settings and computes the card grid. Throws <see cref="SheetLayoutException"/> with a clear reason when impossible.</summary>
    public static SheetGrid CreateGrid(CardSize card, SheetSettings s)
    {
        foreach (var offset in new[] { s.FrontOffsetXMm, s.FrontOffsetYMm, s.BackOffsetXMm, s.BackOffsetYMm })
            if (!(Math.Abs(offset) <= SheetSettings.MaxOffsetMm))
                throw new SheetLayoutException($"Calibration offsets must be between -{SheetSettings.MaxOffsetMm} and {SheetSettings.MaxOffsetMm} mm.");
        if (!card.IsValid) throw new SheetLayoutException("The card size is not valid.");
        if (!s.Paper.IsValid) throw new SheetLayoutException($"The paper size must be between {PaperSize.MinMm} and {PaperSize.MaxMm} mm.");
        if (s.ScalePercent < MinScalePercent || s.ScalePercent > MaxScalePercent) throw new SheetLayoutException($"The print scale must be between {MinScalePercent}% and {MaxScalePercent}%.");
        if (s.MarginLeftMm < 0 || s.MarginTopMm < 0 || s.MarginRightMm < 0 || s.MarginBottomMm < 0) throw new SheetLayoutException("Margins cannot be negative.");
        if (s.SpacingXMm < 0 || s.SpacingYMm < 0) throw new SheetLayoutException("Spacing cannot be negative.");
        if (s.BleedMm < 0 || s.BleedMm > 20) throw new SheetLayoutException("Bleed must be between 0 and 20 mm.");
        if (s.Dpi < 72 || s.Dpi > 1200) throw new SheetLayoutException("The print resolution must be between 72 and 1200 dpi.");
        if (s.Copies < 1 || s.Copies > 999) throw new SheetLayoutException("Copies must be between 1 and 999.");

        var (pageW, pageH) = PageSize(s.Paper, s.Orientation);
        var usableW = pageW - s.MarginLeftMm - s.MarginRightMm;
        var usableH = pageH - s.MarginTopMm - s.MarginBottomMm;
        if (usableW <= 0 || usableH <= 0) throw new SheetLayoutException("The margins leave no printable area.");

        var trimW = card.WidthMm * s.ScalePercent / 100.0;
        var trimH = card.HeightMm * s.ScalePercent / 100.0;
        var cellW = trimW + 2 * s.BleedMm;
        var cellH = trimH + 2 * s.BleedMm;
        const double eps = 1e-9;

        var maxCols = (int)Math.Floor((usableW + s.SpacingXMm + eps) / (cellW + s.SpacingXMm));
        var maxRows = (int)Math.Floor((usableH + s.SpacingYMm + eps) / (cellH + s.SpacingYMm));
        if (maxCols < 1 || maxRows < 1)
            throw new SheetLayoutException($"One card ({cellW:0.#} x {cellH:0.#} mm including bleed) does not fit the printable area ({usableW:0.#} x {usableH:0.#} mm). Reduce the margins, bleed or scale, or choose larger paper or a different orientation.");

        int cols, rows;
        if (s.AutoArrange) { cols = maxCols; rows = maxRows; }
        else
        {
            if (s.Columns < 1 || s.Rows < 1) throw new SheetLayoutException("Columns and rows must be at least 1.");
            if (s.Columns > maxCols || s.Rows > maxRows)
                throw new SheetLayoutException($"{s.Columns} x {s.Rows} cards do not fit on the sheet; at most {maxCols} x {maxRows} fit with these settings.");
            cols = s.Columns; rows = s.Rows;
        }

        var gridW = cols * cellW + (cols - 1) * s.SpacingXMm;
        var gridH = rows * cellH + (rows - 1) * s.SpacingYMm;
        var originX = s.MarginLeftMm + (usableW - gridW) / 2;
        var originY = s.MarginTopMm + (usableH - gridH) / 2;

        var boxes = new List<MmRect>(cols * rows);
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
                boxes.Add(new MmRect(originX + c * (cellW + s.SpacingXMm) + s.BleedMm, originY + r * (cellH + s.SpacingYMm) + s.BleedMm, trimW, trimH));

        var warnings = new List<string>();
        if (s.CropMarks)
        {
            var reach = Math.Max(s.CropMarkOffsetMm, s.BleedMm) + s.CropMarkLengthMm;
            var edgeX = Math.Min(s.MarginLeftMm, s.MarginRightMm) + (usableW - gridW) / 2;
            var edgeY = Math.Min(s.MarginTopMm, s.MarginBottomMm) + (usableH - gridH) / 2;
            if (cols > 1 && s.SpacingXMm < reach - s.BleedMm) warnings.Add("Crop marks of neighbouring columns overlap the next card; increase the horizontal spacing.");
            if (rows > 1 && s.SpacingYMm < reach - s.BleedMm) warnings.Add("Crop marks of neighbouring rows overlap the next card; increase the vertical spacing.");
            if (edgeX < reach - s.BleedMm || edgeY < reach - s.BleedMm) warnings.Add("Crop marks at the sheet edge extend beyond the paper or into the unprintable margin; increase the margins.");
        }
        if (s.RegistrationMarks && Math.Min(Math.Min(s.MarginLeftMm, s.MarginRightMm), Math.Min(s.MarginTopMm, s.MarginBottomMm)) < 6)
            warnings.Add("Registration marks need margins of at least 6 mm; they are drawn but may be clipped by the printer.");
        if (s.Dpi < 150) warnings.Add("Below 150 dpi, text and barcodes may look rough.");
        return new SheetGrid(pageW, pageH, cols, rows, trimW, trimH, s.BleedMm, boxes, warnings);
    }

    /// <summary>
    /// Splits <paramref name="recordCount"/> cards over sheets. With backs, each front sheet is followed by its back sheet whose columns
    /// (or rows) are mirrored so every back lies behind its front when the paper is flipped on the chosen edge.
    /// </summary>
    public static IReadOnlyList<SheetPage> Paginate(int recordCount, SheetGrid grid, SheetSettings s, IReadOnlyList<int>? recordIndices = null)
    {
        if (recordCount < 0) throw new ArgumentOutOfRangeException(nameof(recordCount));
        var indices = recordIndices ?? Enumerable.Range(0, recordCount).ToList();
        var pages = new List<SheetPage>();
        var perSheet = grid.CardsPerSheet;
        var mirrorColumns = FlipMirrorsColumns(s);
        var number = 1;

        for (var start = 0; start < indices.Count; start += perSheet)
        {
            var count = Math.Min(perSheet, indices.Count - start);
            var front = new List<SheetPlacement>(count);
            for (var i = 0; i < count; i++)
                front.Add(new SheetPlacement(i % grid.Columns, i / grid.Columns, indices[start + i]));
            pages.Add(new SheetPage(number++, CardSide.Front, front));

            if (s.PrintBacks)
            {
                var back = front.Select(p => mirrorColumns
                    ? new SheetPlacement(grid.Columns - 1 - p.Column, p.Row, p.RecordIndex)
                    : new SheetPlacement(p.Column, grid.Rows - 1 - p.Row, p.RecordIndex)).ToList();
                pages.Add(new SheetPage(number++, CardSide.Back, back));
            }
        }
        return pages;
    }

    /// <summary>True when flipping the paper mirrors left/right (long-edge flip on portrait or short-edge flip on landscape).</summary>
    public static bool FlipMirrorsColumns(SheetSettings s)
    {
        var portrait = s.Orientation == PaperOrientation.Portrait;
        return s.Duplex == DuplexMode.ShortEdge ? !portrait : portrait;   // no duplex: assume a long-edge flip
    }

    /// <summary>Crop mark segments (mm) for every card of the grid, in page coordinates.</summary>
    public static IReadOnlyList<MmLine> CropMarkLines(SheetGrid grid, SheetSettings s)
    {
        var lines = new List<MmLine>();
        if (!s.CropMarks) return lines;
        var offset = Math.Max(s.CropMarkOffsetMm, grid.BleedMm);
        var len = s.CropMarkLengthMm;
        foreach (var t in grid.TrimBoxes)
        {
            // horizontal and vertical segment away from each of the four trim corners
            lines.Add(new MmLine(t.X - offset - len, t.Y, t.X - offset, t.Y));
            lines.Add(new MmLine(t.X, t.Y - offset - len, t.X, t.Y - offset));
            lines.Add(new MmLine(t.Right + offset, t.Y, t.Right + offset + len, t.Y));
            lines.Add(new MmLine(t.Right, t.Y - offset - len, t.Right, t.Y - offset));
            lines.Add(new MmLine(t.X - offset - len, t.Bottom, t.X - offset, t.Bottom));
            lines.Add(new MmLine(t.X, t.Bottom + offset, t.X, t.Bottom + offset + len));
            lines.Add(new MmLine(t.Right + offset, t.Bottom, t.Right + offset + len, t.Bottom));
            lines.Add(new MmLine(t.Right, t.Bottom + offset, t.Right, t.Bottom + offset + len));
        }
        return lines;
    }

    /// <summary>Four registration marks at the middle of each paper edge (centred in the margin).</summary>
    public static IReadOnlyList<RegistrationMark> RegistrationMarks(SheetGrid grid, SheetSettings s)
    {
        if (!s.RegistrationMarks) return Array.Empty<RegistrationMark>();
        var r = Math.Clamp(Math.Min(Math.Min(s.MarginLeftMm, s.MarginRightMm), Math.Min(s.MarginTopMm, s.MarginBottomMm)) / 2 - 0.5, 1, 2.5);
        return new[]
        {
            new RegistrationMark(grid.PageWidthMm / 2, s.MarginTopMm / 2, r),
            new RegistrationMark(grid.PageWidthMm / 2, grid.PageHeightMm - s.MarginBottomMm / 2, r),
            new RegistrationMark(s.MarginLeftMm / 2, grid.PageHeightMm / 2, r),
            new RegistrationMark(grid.PageWidthMm - s.MarginRightMm / 2, grid.PageHeightMm / 2, r),
        };
    }

    /// <summary>Pixel size of a whole sheet at the given dpi.</summary>
    public static (int Width, int Height) SheetPixels(SheetGrid grid, int dpi) =>
        ((int)Math.Round(grid.PageWidthMm / 25.4 * dpi), (int)Math.Round(grid.PageHeightMm / 25.4 * dpi));
}

public static class BleedDesign
{
    /// <summary>
    /// Returns a design that is <paramref name="bleedMm"/> larger on every side: every object moves by the bleed and the card
    /// background colour fills the new border. Artwork is not stretched into the bleed, so images that reach the card edge should be
    /// extended by the designer (documented limitation).
    /// </summary>
    public static CardDesign Expand(CardDesign design, double bleedMm)
    {
        if (bleedMm <= 0) return design;
        DesignSurface Shift(DesignSurface s) => s with { Elements = System.Collections.Immutable.ImmutableList.CreateRange(s.Elements.Select(e => MoveBy(e, bleedMm))) };
        return design with
        {
            Size = new CardSize(design.Size.WidthMm + 2 * bleedMm, design.Size.HeightMm + 2 * bleedMm),
            Front = Shift(design.Front),
            Back = Shift(design.Back)
        };
    }

    private static DesignElement MoveBy(DesignElement e, double d) => e switch
    {
        TextElement t => t with { X = t.X + d, Y = t.Y + d },
        ImageElement i => i with { X = i.X + d, Y = i.Y + d },
        ShapeElement s => s with { X = s.X + d, Y = s.Y + d },
        BarcodeElement b => b with { X = b.X + d, Y = b.Y + d },
        _ => e
    };
}
