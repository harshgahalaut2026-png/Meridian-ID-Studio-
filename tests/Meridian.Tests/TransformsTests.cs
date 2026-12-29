using Meridian.Core.Design;
using Xunit;

namespace Meridian.Tests;

public class TransformsTests
{
    private static ShapeElement Box(double x, double y, double w, double h, double rot = 0) =>
        new() { X = x, Y = y, Width = w, Height = h, RotationDeg = rot };

    [Fact]
    public void Handle_positions_unrotated()
    {
        var e = Box(0, 0, 20, 10);
        var tr = Transforms.HandlePosition(e, ResizeHandle.TopRight);
        Assert.Equal(20, tr.X, 6);
        Assert.Equal(0, tr.Y, 6);
        var rot = Transforms.RotateHandlePosition(e);
        Assert.Equal(10, rot.X, 6);
        Assert.Equal(-Transforms.RotateHandleOffsetMm, rot.Y, 6);
    }

    [Fact]
    public void Handle_positions_follow_rotation()
    {
        var e = Box(0, 0, 20, 10, 90);   // centre (10,5); local top-right (10,-5)
        var tr = Transforms.HandlePosition(e, ResizeHandle.TopRight);
        Assert.Equal(15, tr.X, 6);
        Assert.Equal(15, tr.Y, 6);
    }

    [Fact]
    public void Local_world_conversion_round_trips()
    {
        var e = Box(7, 3, 20, 10, 37);
        var w = Transforms.LocalToWorld(e, 4.5, -2.5);
        var l = Transforms.WorldToLocal(e, w.X, w.Y);
        Assert.Equal(4.5, l.X, 6);
        Assert.Equal(-2.5, l.Y, 6);
    }

    [Fact]
    public void Resize_right_handle_keeps_left_edge_fixed()
    {
        var r = Transforms.Resize(Box(10, 10, 20, 10), ResizeHandle.Right, 40, 15, 0.5);
        Assert.Equal(10, r.X, 6);
        Assert.Equal(10, r.Y, 6);
        Assert.Equal(30, r.Width, 6);
        Assert.Equal(10, r.Height, 6);
    }

    [Fact]
    public void Resize_top_left_keeps_bottom_right_corner_fixed()
    {
        var r = Transforms.Resize(Box(10, 10, 20, 10), ResizeHandle.TopLeft, 5, 0, 0.5);
        Assert.Equal(5, r.X, 6);
        Assert.Equal(0, r.Y, 6);
        Assert.Equal(25, r.Width, 6);
        Assert.Equal(20, r.Height, 6);
        Assert.Equal(30, r.X + r.Width, 6);
        Assert.Equal(20, r.Y + r.Height, 6);
    }

    [Fact]
    public void Resize_never_goes_below_the_minimum_and_does_not_flip()
    {
        var r = Transforms.Resize(Box(10, 10, 20, 10), ResizeHandle.Right, -50, 15, 0.5);
        Assert.Equal(0.5, r.Width, 6);
        Assert.Equal(10, r.X, 6);
    }

    [Fact]
    public void Resize_edge_handles_leave_the_other_dimension_alone()
    {
        var r = Transforms.Resize(Box(10, 10, 20, 10), ResizeHandle.Bottom, 999, 30, 0.5);
        Assert.Equal(10, r.X, 6);
        Assert.Equal(20, r.Width, 6);
        Assert.Equal(10, r.Y, 6);
        Assert.Equal(20, r.Height, 6);
    }

    [Fact]
    public void Resize_on_a_rotated_element_keeps_the_opposite_edge_fixed()
    {
        // 90 degrees: local +x points down on the card
        var r = Transforms.Resize(Box(0, 0, 20, 10, 90), ResizeHandle.Right, 10, 25, 0.5);
        Assert.Equal(-5, r.X, 6);
        Assert.Equal(5, r.Y, 6);
        Assert.Equal(30, r.Width, 6);
        Assert.Equal(10, r.Height, 6);
    }

    [Fact]
    public void Corner_resize_with_aspect_lock_scales_proportionally()
    {
        var r = Transforms.Resize(Box(0, 0, 20, 10), ResizeHandle.BottomRight, 30, 10, 0.5, keepAspect: true);
        Assert.Equal(0, r.X, 6);
        Assert.Equal(0, r.Y, 6);
        Assert.Equal(30, r.Width, 6);
        Assert.Equal(15, r.Height, 6);
    }

    [Theory]
    [InlineData(0.0, -10.0, 0.0)]     // pointer straight above the centre
    [InlineData(10.0, 0.0, 90.0)]     // to the right
    [InlineData(0.0, 10.0, 180.0)]    // below
    [InlineData(-10.0, 0.0, 270.0)]   // to the left
    public void Angle_from_pointer_points_the_rotate_handle_at_the_pointer(double dx, double dy, double expected)
    {
        var e = Box(0, 0, 20, 10);       // centre (10,5)
        Assert.Equal(expected, Transforms.AngleFromPointer(e, 10 + dx, 5 + dy), 6);
    }

    [Fact]
    public void Angle_snaps_to_steps_and_wraps()
    {
        var e = Box(0, 0, 20, 10);
        Assert.Equal(45, Transforms.AngleFromPointer(e, 10 + 10, 5 - 8.5, 15), 6);   // about 49 degrees -> 45
        Assert.Equal(0, Transforms.AngleFromPointer(e, 10 - 0.5, 5 - 10, 15), 6);    // about 357 degrees -> 360 -> 0
    }
}

public class DistributeTests
{
    private static ShapeElement Box(double x, double y) => new() { X = x, Y = y, Width = 10, Height = 10 };

    [Fact]
    public void Horizontal_distribution_equalises_gaps_and_keeps_outer_elements()
    {
        var editor = new DesignEditor(CardDesign.Create(new CardSize(100, 60)));
        var a = editor.Add(Box(0, 0));
        var b = editor.Add(Box(15, 20));
        var c = editor.Add(Box(90, 40));

        Assert.Equal(3, editor.Distribute(new[] { a.Id, b.Id, c.Id }, horizontal: true));
        var xs = editor.ActiveSurface.Elements.Select(e => e.X).ToArray();
        Assert.Equal(new[] { 0.0, 45.0, 90.0 }, xs.Select(x => Math.Round(x, 6)).ToArray());
        Assert.Equal(new[] { 0.0, 20.0, 40.0 }, editor.ActiveSurface.Elements.Select(e => e.Y).ToArray());   // y untouched
    }

    [Fact]
    public void Vertical_distribution_works_with_unsorted_input()
    {
        var editor = new DesignEditor(CardDesign.Create(new CardSize(100, 100)));
        var top = editor.Add(Box(0, 0));
        var mid = editor.Add(Box(0, 10));
        var bottom = editor.Add(Box(0, 90));
        Assert.Equal(3, editor.Distribute(new[] { bottom.Id, top.Id, mid.Id }, horizontal: false));
        Assert.Equal(45, editor.ActiveSurface.Elements.Single(e => e.Id == mid.Id).Y, 6);
    }

    [Fact]
    public void Fewer_than_three_elements_are_not_distributed_and_create_no_history()
    {
        var editor = new DesignEditor();
        var a = editor.Add(Box(0, 0));
        var b = editor.Add(Box(30, 0));
        var depth = editor.UndoDepth;
        Assert.Equal(0, editor.Distribute(new[] { a.Id, b.Id }, true));
        Assert.Equal(depth, editor.UndoDepth);
    }
}
