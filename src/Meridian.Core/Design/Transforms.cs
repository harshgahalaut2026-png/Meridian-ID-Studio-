namespace Meridian.Core.Design;

public enum ResizeHandle { TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left }

/// <summary>
/// Pure maths used by the designer canvas for handles, resizing and rotation. All values are millimetres / degrees.
/// Rotation is clockwise around the element centre (screen coordinates, y grows downwards).
/// </summary>
public static class Transforms
{
    public const double RotateHandleOffsetMm = 6;

    public static (int Sx, int Sy) Direction(ResizeHandle handle) => handle switch
    {
        ResizeHandle.TopLeft => (-1, -1),
        ResizeHandle.Top => (0, -1),
        ResizeHandle.TopRight => (1, -1),
        ResizeHandle.Right => (1, 0),
        ResizeHandle.BottomRight => (1, 1),
        ResizeHandle.Bottom => (0, 1),
        ResizeHandle.BottomLeft => (-1, 1),
        _ => (-1, 0)
    };

    /// <summary>Converts a point in the element's local frame (origin = centre, unrotated axes) to card coordinates.</summary>
    public static (double X, double Y) LocalToWorld(DesignElement e, double lx, double ly)
    {
        var a = e.RotationDeg * Math.PI / 180.0;
        var cos = Math.Cos(a);
        var sin = Math.Sin(a);
        return (e.X + e.Width / 2 + lx * cos - ly * sin, e.Y + e.Height / 2 + lx * sin + ly * cos);
    }

    public static (double X, double Y) WorldToLocal(DesignElement e, double wx, double wy)
    {
        var a = e.RotationDeg * Math.PI / 180.0;
        var cos = Math.Cos(a);
        var sin = Math.Sin(a);
        var dx = wx - (e.X + e.Width / 2);
        var dy = wy - (e.Y + e.Height / 2);
        return (dx * cos + dy * sin, -dx * sin + dy * cos);
    }

    public static (double X, double Y) HandlePosition(DesignElement e, ResizeHandle handle)
    {
        var (sx, sy) = Direction(handle);
        return LocalToWorld(e, sx * e.Width / 2, sy * e.Height / 2);
    }

    public static (double X, double Y) RotateHandlePosition(DesignElement e) =>
        LocalToWorld(e, 0, -e.Height / 2 - RotateHandleOffsetMm);

    /// <summary>
    /// New bounds when a handle is dragged to the card point (wx, wy). The opposite edge/corner stays fixed,
    /// also for rotated elements. keepAspect only applies to corner handles.
    /// </summary>
    public static (double X, double Y, double Width, double Height) Resize(
        DesignElement e, ResizeHandle handle, double wx, double wy, double minMm, bool keepAspect = false)
    {
        var (sx, sy) = Direction(handle);
        var (px, py) = WorldToLocal(e, wx, wy);
        double w = e.Width, h = e.Height;
        var ax = -sx * e.Width / 2;
        var ay = -sy * e.Height / 2;

        if (sx != 0) w = Math.Max(minMm, sx * (px - ax));
        if (sy != 0) h = Math.Max(minMm, sy * (py - ay));

        if (keepAspect && sx != 0 && sy != 0)
        {
            var scale = Math.Max(w / e.Width, h / e.Height);
            w = Math.Max(minMm, e.Width * scale);
            h = Math.Max(minMm, e.Height * scale);
        }

        var mx = sx != 0 ? ax + sx * w / 2 : 0;   // new centre relative to the old centre (local frame)
        var my = sy != 0 ? ay + sy * h / 2 : 0;
        var (cx, cy) = LocalToWorld(e, mx, my);
        return (cx - w / 2, cy - h / 2, w, h);
    }

    /// <summary>Rotation (0-360) that points the rotate handle (above the element) at the pointer. snapDeg &gt; 0 snaps to multiples.</summary>
    public static double AngleFromPointer(DesignElement e, double wx, double wy, double snapDeg = 0)
    {
        var cx = e.X + e.Width / 2;
        var cy = e.Y + e.Height / 2;
        var deg = Math.Atan2(wy - cy, wx - cx) * 180.0 / Math.PI + 90.0;
        deg = ((deg % 360) + 360) % 360;
        if (snapDeg > 0) deg = (Math.Round(deg / snapDeg) * snapDeg) % 360;
        return deg;
    }
}
