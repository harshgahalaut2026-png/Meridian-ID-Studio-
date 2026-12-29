using Meridian.Core.Design;
using Meridian.Core.Printing;

namespace Meridian.Core.Batch;

public static class SheetPresets
{
    public static IReadOnlyList<int> CardsPerPage { get; } = new[] { 2, 4, 6, 8, 10, 12 };

    /// <summary>
    /// Finds columns x rows and an orientation that hold exactly <paramref name="cards"/> cards at their real size. Cards are never
    /// scaled or stretched. The requested margins are tried first, then 5 mm. Returns null when nothing fits.
    /// </summary>
    public static SheetSettings? Fit(CardSize card, int cards, SheetSettings basis)
    {
        if (cards < 1) return null;
        var narrow = basis with
        {
            MarginLeftMm = Math.Min(basis.MarginLeftMm, 5), MarginTopMm = Math.Min(basis.MarginTopMm, 5),
            MarginRightMm = Math.Min(basis.MarginRightMm, 5), MarginBottomMm = Math.Min(basis.MarginBottomMm, 5)
        };
        foreach (var margins in new[] { basis, narrow })
            foreach (var orientation in new[] { PaperOrientation.Portrait, PaperOrientation.Landscape })
                // most balanced arrangement first (2 x 4 before 1 x 8)
                foreach (var columns in Enumerable.Range(1, cards).Where(c => cards % c == 0).OrderBy(c => Math.Abs(c - cards / c)).ThenBy(c => c))
                {
                    var candidate = margins with { Orientation = orientation, AutoArrange = false, Columns = columns, Rows = cards / columns };
                    try { SheetPlanner.CreateGrid(card, candidate); return candidate; }
                    catch (SheetLayoutException) { }
                }
        return null;
    }

    /// <summary>The largest preset count that fits, for the warning shown when the chosen one does not.</summary>
    public static int? LargestFitting(CardSize card, SheetSettings basis) =>
        CardsPerPage.Reverse().Where(n => Fit(card, n, basis) is not null).Select(n => (int?)n).FirstOrDefault();
}
