namespace Meridian.Core.Design;

public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width / 2;
    public double CenterY => Y + Height / 2;

    public bool Contains(double px, double py) => px >= X && px <= Right && py >= Y && py <= Bottom;
    public bool Intersects(RectD o) => X < o.Right && Right > o.X && Y < o.Bottom && Bottom > o.Y;

    public static RectD Union(RectD a, RectD b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        return new RectD(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }
}

public static class Geometry
{
    public static RectD BoundsOf(DesignElement e) => new(e.X, e.Y, e.Width, e.Height);

    /// <summary>Axis-aligned bounds of the element after rotation about its centre.</summary>
    public static RectD RotatedBounds(DesignElement e)
    {
        var rad = e.RotationDeg * Math.PI / 180.0;
        var cos = Math.Abs(Math.Cos(rad));
        var sin = Math.Abs(Math.Sin(rad));
        var w = e.Width * cos + e.Height * sin;
        var h = e.Width * sin + e.Height * cos;
        var cx = e.X + e.Width / 2;
        var cy = e.Y + e.Height / 2;
        return new RectD(cx - w / 2, cy - h / 2, w, h);
    }

    /// <summary>True when the point (mm) lies inside the rotated element.</summary>
    public static bool HitTest(DesignElement e, double px, double py)
    {
        var dx = px - (e.X + e.Width / 2);
        var dy = py - (e.Y + e.Height / 2);
        var a = e.RotationDeg * Math.PI / 180.0;
        var rx = dx * Math.Cos(a) + dy * Math.Sin(a);
        var ry = -dx * Math.Sin(a) + dy * Math.Cos(a);
        return Math.Abs(rx) <= e.Width / 2 + 1e-9 && Math.Abs(ry) <= e.Height / 2 + 1e-9;
    }

    public static RectD? UnionOf(IEnumerable<RectD> rects)
    {
        RectD? result = null;
        foreach (var r in rects) result = result is null ? r : RectD.Union(result.Value, r);
        return result;
    }
}

public readonly record struct GuideLine(bool Vertical, double PositionMm);

public sealed record SnapResult(double Dx, double Dy, IReadOnlyList<GuideLine> Guides);

public sealed record SnapOptions(
    bool ToObjects = true, bool ToCard = true, bool ToGrid = false,
    double GridMm = 5.0, double ThresholdMm = 1.0)
{
    public IReadOnlyList<double> GuidesX { get; init; } = Array.Empty<double>();
    public IReadOnlyList<double> GuidesY { get; init; } = Array.Empty<double>();
}

/// <summary>Computes the extra shift that snaps a moving rectangle to card edges/centre, other objects and the grid.</summary>
public static class SnapEngine
{
    public static SnapResult Snap(RectD moving, IReadOnlyCollection<RectD> others, CardSize card, SnapOptions options)
    {
        var xTargets = new List<double>();
        var yTargets = new List<double>();
        if (options.ToCard)
        {
            xTargets.AddRange(new[] { 0.0, card.WidthMm / 2, card.WidthMm });
            yTargets.AddRange(new[] { 0.0, card.HeightMm / 2, card.HeightMm });
        }
        if (options.ToObjects)
        {
            foreach (var r in others)
            {
                xTargets.AddRange(new[] { r.X, r.CenterX, r.Right });
                yTargets.AddRange(new[] { r.Y, r.CenterY, r.Bottom });
            }
        }

        xTargets.AddRange(options.GuidesX);
        yTargets.AddRange(options.GuidesY);

        var guides = new List<GuideLine>();
        var dx = Best(new[] { moving.X, moving.CenterX, moving.Right }, xTargets, options.ThresholdMm, out var gx);
        if (dx is not null) guides.Add(new GuideLine(true, gx));
        else if (options.ToGrid) dx = GridDelta(moving.X, options);

        var dy = Best(new[] { moving.Y, moving.CenterY, moving.Bottom }, yTargets, options.ThresholdMm, out var gy);
        if (dy is not null) guides.Add(new GuideLine(false, gy));
        else if (options.ToGrid) dy = GridDelta(moving.Y, options);

        return new SnapResult(dx ?? 0, dy ?? 0, guides);
    }

    /// <summary>Snapping for a resize handle: only the axes that handle can change are adjusted.</summary>
    public static SnapResult SnapHandle(double xMm, double yMm, ResizeHandle handle, IReadOnlyCollection<RectD> others, CardSize card, SnapOptions options)
    {
        var (sx, sy) = Transforms.Direction(handle);
        var r = Snap(new RectD(xMm, yMm, 0, 0), others, card, options);
        return new SnapResult(sx == 0 ? 0 : r.Dx, sy == 0 ? 0 : r.Dy,
            r.Guides.Where(g => g.Vertical ? sx != 0 : sy != 0).ToList());
    }

    private static double? Best(double[] edges, List<double> targets, double threshold, out double guide)
    {
        double? best = null;
        guide = 0;
        foreach (var edge in edges)
            foreach (var target in targets)
            {
                var d = target - edge;
                if (Math.Abs(d) <= threshold && (best is null || Math.Abs(d) < Math.Abs(best.Value) - 1e-9))
                {
                    best = d;
                    guide = target;
                }
            }
        return best;
    }

    private static double? GridDelta(double edge, SnapOptions o)
    {
        if (o.GridMm <= 0) return null;
        var d = Math.Round(edge / o.GridMm) * o.GridMm - edge;
        return Math.Abs(d) <= o.ThresholdMm ? d : null;
    }
}

public static class DesignAnalysis
{
    /// <summary>Visible elements whose rotated bounds are not completely inside the card (clipping check).</summary>
    public static IReadOnlyList<Guid> FindOutsideCard(CardDesign design, CardSide side, double toleranceMm = 0.01)
    {
        var w = design.Size.WidthMm;
        var h = design.Size.HeightMm;
        return design.GetSurface(side).Elements
            .Where(e => e.Visible)
            .Where(e =>
            {
                var b = Geometry.RotatedBounds(e);
                return b.X < -toleranceMm || b.Y < -toleranceMm || b.Right > w + toleranceMm || b.Bottom > h + toleranceMm;
            })
            .Select(e => e.Id)
            .ToList();
    }
}
