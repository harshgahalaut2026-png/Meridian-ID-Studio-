using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Xunit;

namespace Meridian.Tests;

public class CardSizeTests
{
    [Fact]
    public void Cr80_has_iso_id1_dimensions_and_is_landscape()
    {
        Assert.Equal(85.60, CardSize.Cr80.WidthMm, 2);
        Assert.Equal(53.98, CardSize.Cr80.HeightMm, 2);
        Assert.Equal(CardOrientation.Landscape, CardSize.Cr80.Orientation);
    }

    [Fact]
    public void Portrait_swaps_dimensions_and_round_trips()
    {
        var portrait = CardSize.Cr80.WithOrientation(CardOrientation.Portrait);
        Assert.Equal(53.98, portrait.WidthMm, 2);
        Assert.Equal(85.60, portrait.HeightMm, 2);
        Assert.Equal(CardSize.Cr80, portrait.WithOrientation(CardOrientation.Landscape));
        Assert.Equal(portrait, portrait.WithOrientation(CardOrientation.Portrait));
    }

    [Theory]
    [InlineData(5.0, 50.0, false)]
    [InlineData(50.0, 600.0, false)]
    [InlineData(10.0, 500.0, true)]
    [InlineData(86.0, 54.0, true)]
    public void TryCreate_enforces_limits(double w, double h, bool ok) =>
        Assert.Equal(ok, CardSize.TryCreate(w, h, out _));

    [Fact]
    public void All_presets_are_valid() => Assert.All(CardSize.Presets, p => Assert.True(p.Size.IsValid));

    [Theory]
    [InlineData("#FFFFFF", true)]
    [InlineData("#80FF00AA", true)]
    [InlineData("red", false)]
    [InlineData("#FFF", false)]
    [InlineData(null, false)]
    public void ColorHex_validation(string? value, bool ok) => Assert.Equal(ok, ColorHex.IsValid(value));
}

public class GeometryTests
{
    [Fact]
    public void Rotating_90_degrees_swaps_bounds_around_the_centre()
    {
        var e = new ShapeElement { X = 0, Y = 0, Width = 20, Height = 10, RotationDeg = 90 };
        var b = Geometry.RotatedBounds(e);
        Assert.Equal(5, b.X, 6);
        Assert.Equal(-5, b.Y, 6);
        Assert.Equal(10, b.Width, 6);
        Assert.Equal(20, b.Height, 6);
    }

    [Fact]
    public void HitTest_respects_rotation()
    {
        var e = new ShapeElement { X = 0, Y = 0, Width = 20, Height = 2, RotationDeg = 90 };
        Assert.True(Geometry.HitTest(e, 10, 9));    // vertical after rotation
        Assert.False(Geometry.HitTest(e, 19, 1));   // inside unrotated box, outside rotated one
    }

    [Fact]
    public void Snap_to_card_centre_within_threshold()
    {
        var moving = new RectD(37.5, 10, 10, 10); // centre x 42.5, card centre 42.8
        var result = SnapEngine.Snap(moving, Array.Empty<RectD>(), CardSize.Cr80, new SnapOptions(ThresholdMm: 1));
        Assert.Equal(0.3, result.Dx, 6);
        Assert.Contains(result.Guides, g => g.Vertical && Math.Abs(g.PositionMm - 42.8) < 1e-9);
    }

    [Fact]
    public void Snap_to_neighbour_edge_and_ignore_far_targets()
    {
        var others = new[] { new RectD(30, 30, 10, 10) };
        var near = SnapEngine.Snap(new RectD(40.4, 12, 8, 8), others, CardSize.Cr80, new SnapOptions(ToCard: false, ThresholdMm: 1));
        Assert.Equal(-0.4, near.Dx, 6);   // left edge to neighbour's right edge (40)
        Assert.Equal(0, near.Dy, 6);      // nothing within 1 mm vertically
        var far = SnapEngine.Snap(new RectD(60, 12, 8, 8), others, CardSize.Cr80, new SnapOptions(ToCard: false, ThresholdMm: 1));
        Assert.Equal(0, far.Dx, 6);
        Assert.Empty(far.Guides);
    }

    [Fact]
    public void Snap_to_grid_when_enabled()
    {
        var o = new SnapOptions(ToObjects: false, ToCard: false, ToGrid: true, GridMm: 5, ThresholdMm: 1);
        var r = SnapEngine.Snap(new RectD(9.4, 4.7, 10, 10), Array.Empty<RectD>(), CardSize.Cr80, o);
        Assert.Equal(0.6, r.Dx, 6);
        Assert.Equal(0.3, r.Dy, 6);
        Assert.Empty(r.Guides);
    }

    [Fact]
    public void FindOutsideCard_reports_overflowing_visible_elements_only()
    {
        var editor = new DesignEditor(CardDesign.Create(new CardSize(80, 50)));
        var inside = editor.Add(new TextElement { X = 5, Y = 5, Width = 20, Height = 10 });
        var outside = editor.Add(new TextElement { X = 70, Y = 5, Width = 20, Height = 10 });
        var hidden = editor.Add(new TextElement { X = 100, Y = 5, Width = 20, Height = 10, Visible = false });
        var ids = DesignAnalysis.FindOutsideCard(editor.Design, CardSide.Front);
        Assert.Equal(new[] { outside.Id }, ids);
        Assert.DoesNotContain(inside.Id, ids);
        Assert.DoesNotContain(hidden.Id, ids);
    }
}

public class DesignEditorTests
{
    private static TextElement Box(double x = 0, double y = 0, double w = 20, double h = 10, string name = "") =>
        new() { X = x, Y = y, Width = w, Height = h, Name = name };

    private static List<string> Names(DesignEditor e) => e.ActiveSurface.Elements.Select(x => x.Name).ToList();

    [Fact]
    public void Add_selects_new_element_and_undo_redo_restore_state()
    {
        var editor = new DesignEditor();
        var a = editor.Add(Box(name: "A"));
        Assert.Equal(new[] { a.Id }, editor.Selection);
        Assert.True(editor.CanUndo);

        Assert.True(editor.Undo());
        Assert.Empty(editor.ActiveSurface.Elements);
        Assert.Empty(editor.Selection);   // selection pruned
        Assert.True(editor.CanRedo);

        Assert.True(editor.Redo());
        Assert.Single(editor.ActiveSurface.Elements);
        Assert.False(editor.Undo() && editor.Undo());
    }

    [Fact]
    public void New_action_clears_redo_history()
    {
        var editor = new DesignEditor();
        editor.Add(Box(name: "A"));
        editor.Undo();
        editor.Add(Box(name: "B"));
        Assert.False(editor.CanRedo);
    }

    [Fact]
    public void Add_rejects_too_small_elements()
    {
        var editor = new DesignEditor();
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.Add(Box(w: 0.1)));
    }

    [Fact]
    public void Move_changes_position_but_never_moves_locked_elements()
    {
        var editor = new DesignEditor();
        var free = editor.Add(Box(10, 10, name: "free"));
        var locked = editor.Add(Box(30, 10, name: "locked") with { Locked = true });

        var moved = editor.Move(new[] { free.Id, locked.Id }, 5, -2);

        Assert.Equal(1, moved);
        var elements = editor.ActiveSurface.Elements;
        Assert.Equal(15, elements.Single(e => e.Id == free.Id).X, 6);
        Assert.Equal(8, elements.Single(e => e.Id == free.Id).Y, 6);
        Assert.Equal(30, elements.Single(e => e.Id == locked.Id).X, 6);
    }

    [Fact]
    public void Locked_elements_cannot_be_deleted_resized_or_rotated_until_unlocked()
    {
        var editor = new DesignEditor();
        var e = editor.Add(Box(10, 10));
        editor.SetLocked(new[] { e.Id }, true);

        Assert.Equal(0, editor.Remove(new[] { e.Id }));
        Assert.False(editor.SetBounds(e.Id, 0, 0, 5, 5));
        Assert.Equal(0, editor.SetRotation(new[] { e.Id }, 45));

        editor.SetLocked(new[] { e.Id }, false);
        Assert.True(editor.SetBounds(e.Id, 1, 2, 30, 8));
        Assert.Equal(1, editor.SetRotation(new[] { e.Id }, -90));
        Assert.Equal(270, editor.ActiveSurface.Elements[0].RotationDeg, 6);
        Assert.Equal(1, editor.Remove(new[] { e.Id }));
    }

    [Fact]
    public void SetBounds_enforces_minimum_size()
    {
        var editor = new DesignEditor();
        var e = editor.Add(Box());
        editor.SetBounds(e.Id, 0, 0, 0, -3);
        var result = editor.ActiveSurface.Elements[0];
        Assert.Equal(DesignEditor.MinElementMm, result.Width, 6);
        Assert.Equal(DesignEditor.MinElementMm, result.Height, 6);
    }

    [Fact]
    public void Update_changes_text_properties_and_keeps_the_id()
    {
        var editor = new DesignEditor();
        var t = editor.Add(new TextElement { Width = 30, Height = 8, Text = "Hello" });
        var ok = editor.Update(t.Id, e => ((TextElement)e) with
        {
            Text = "World", Bold = true, Italic = true, Underline = true, FontSizePt = 14,
            FontFamily = "Arial", ColorHex = "#FF0000", HorizontalAlign = HorizontalAlign.Center, Id = Guid.NewGuid()
        });
        Assert.True(ok);
        var r = Assert.IsType<TextElement>(editor.ActiveSurface.Elements.Single());
        Assert.Equal(t.Id, r.Id);
        Assert.Equal("World", r.Text);
        Assert.True(r.Bold && r.Italic && r.Underline);
        Assert.Equal(14, r.FontSizePt);
        Assert.Equal("Arial", r.FontFamily);
        Assert.Equal(HorizontalAlign.Center, r.HorizontalAlign);
    }

    [Fact]
    public void Duplicate_creates_offset_copies_with_new_ids_and_selects_them()
    {
        var editor = new DesignEditor();
        var a = editor.Add(Box(10, 10, name: "A"));
        var ids = editor.Duplicate(new[] { a.Id }, 3);
        Assert.Single(ids);
        Assert.NotEqual(a.Id, ids[0]);
        var copy = editor.ActiveSurface.Elements.Single(e => e.Id == ids[0]);
        Assert.Equal(13, copy.X, 6);
        Assert.Equal(13, copy.Y, 6);
        Assert.Equal(ids, editor.Selection);
    }

    [Fact]
    public void Group_moves_together_and_duplicate_keeps_a_separate_group()
    {
        var editor = new DesignEditor();
        var a = editor.Add(Box(0, 0, name: "A"));
        var b = editor.Add(Box(30, 0, name: "B"));
        Assert.NotNull(editor.Group(new[] { a.Id, b.Id }));

        editor.Select(new[] { a.Id });                       // selecting one member selects the group
        Assert.Equal(2, editor.Selection.Count);

        editor.Move(new[] { a.Id }, 4, 0);
        Assert.Equal(new[] { 4.0, 34.0 }, editor.ActiveSurface.Elements.Select(e => e.X).ToArray());

        var copies = editor.Duplicate(editor.Selection.ToList());
        var groupIds = editor.ActiveSurface.Elements.Where(e => copies.Contains(e.Id)).Select(e => e.GroupId).Distinct().ToList();
        Assert.Single(groupIds);
        Assert.NotNull(groupIds[0]);
        Assert.NotEqual(editor.ActiveSurface.Elements.First().GroupId, groupIds[0]);

        Assert.Equal(2, editor.Ungroup(new[] { a.Id }));
        Assert.Null(editor.ActiveSurface.Elements.First().GroupId);
    }

    [Fact]
    public void Group_needs_at_least_two_elements()
    {
        var editor = new DesignEditor();
        var a = editor.Add(Box());
        Assert.Null(editor.Group(new[] { a.Id }));
    }

    [Fact]
    public void ZOrder_moves_selected_elements_one_step_or_to_the_ends()
    {
        var editor = new DesignEditor();
        var a = editor.Add(Box(name: "A"));
        var b = editor.Add(Box(name: "B"));
        var c = editor.Add(Box(name: "C"));

        Assert.True(editor.Reorder(new[] { a.Id }, ZOrderMove.BringForward));
        Assert.Equal(new[] { "B", "A", "C" }, Names(editor));
        Assert.True(editor.Reorder(new[] { c.Id }, ZOrderMove.SendBackward));
        Assert.Equal(new[] { "B", "C", "A" }, Names(editor));
        Assert.True(editor.Reorder(new[] { b.Id }, ZOrderMove.BringToFront));
        Assert.Equal(new[] { "C", "A", "B" }, Names(editor));
        Assert.True(editor.Reorder(new[] { b.Id, a.Id }, ZOrderMove.SendToBack));
        Assert.Equal(new[] { "A", "B", "C" }, Names(editor));   // relative order of the selection is kept
        Assert.False(editor.Reorder(new[] { c.Id }, ZOrderMove.BringToFront));   // already on top: no change, no history
    }

    [Fact]
    public void Align_single_element_to_card_and_multiple_to_selection()
    {
        var editor = new DesignEditor(CardDesign.Create(new CardSize(100, 60)));
        var a = editor.Add(Box(10, 10, 20, 10, "A"));
        editor.Align(new[] { a.Id }, AlignMode.CenterHorizontal);
        Assert.Equal(40, editor.ActiveSurface.Elements[0].X, 6);   // (100-20)/2
        editor.Align(new[] { a.Id }, AlignMode.Bottom);
        Assert.Equal(50, editor.ActiveSurface.Elements[0].Y, 6);   // 60-10

        var b = editor.Add(Box(70, 5, 10, 10, "B"));
        editor.Align(new[] { a.Id, b.Id }, AlignMode.Left);
        Assert.Equal(40, editor.ActiveSurface.Elements.Single(e => e.Id == b.Id).X, 6);  // selection left edge is A's x
    }

    [Fact]
    public void Copy_paste_creates_new_unlocked_elements_with_growing_offset()
    {
        var editor = new DesignEditor();
        var a = editor.Add(Box(10, 10, name: "A"));
        editor.SetLocked(new[] { a.Id }, true);
        Assert.Equal(1, editor.Copy(new[] { a.Id }));

        var p1 = editor.Paste();
        var p2 = editor.Paste();
        Assert.Equal(3, editor.ActiveSurface.Elements.Count);
        Assert.NotEqual(p1[0], p2[0]);
        var first = editor.ActiveSurface.Elements.Single(e => e.Id == p1[0]);
        var second = editor.ActiveSurface.Elements.Single(e => e.Id == p2[0]);
        Assert.Equal(12, first.X, 6);
        Assert.Equal(14, second.X, 6);
        Assert.False(first.Locked);
    }

    [Fact]
    public void Paste_with_empty_clipboard_does_nothing()
    {
        var editor = new DesignEditor();
        Assert.Empty(editor.Paste());
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void Front_and_back_are_independent_and_elements_can_be_copied_across()
    {
        var editor = new DesignEditor();
        var logo = editor.Add(new ShapeElement { X = 5, Y = 5, Width = 10, Height = 10, Name = "logo" });

        editor.SwitchSide(CardSide.Back);
        Assert.Empty(editor.ActiveSurface.Elements);
        editor.Add(Box(name: "terms"));

        editor.SwitchSide(CardSide.Front);
        Assert.Equal(new[] { "logo" }, Names(editor));
        Assert.Equal(1, editor.CopyToOtherSide(new[] { logo.Id }));
        Assert.Equal(CardSide.Front, editor.ActiveSide);

        editor.SwitchSide(CardSide.Back);
        Assert.Equal(new[] { "terms", "logo" }, Names(editor));
        Assert.NotEqual(logo.Id, editor.ActiveSurface.Elements.Last().Id);
        Assert.Equal(5, editor.ActiveSurface.Elements.Last().X, 6);
    }

    [Fact]
    public void Switching_side_clears_selection_but_is_not_an_undo_step()
    {
        var editor = new DesignEditor();
        editor.Add(Box());
        var depth = editor.UndoDepth;
        editor.SwitchSide(CardSide.Back);
        Assert.Empty(editor.Selection);
        Assert.Equal(depth, editor.UndoDepth);
    }

    [Fact]
    public void Batch_turns_many_moves_into_one_undo_step()
    {
        var editor = new DesignEditor();
        var a = editor.Add(Box(0, 0));
        var depth = editor.UndoDepth;
        using (editor.BeginBatch())
        {
            for (var i = 0; i < 10; i++) editor.Move(new[] { a.Id }, 1, 0);
        }
        Assert.Equal(depth + 1, editor.UndoDepth);
        Assert.Equal(10, editor.ActiveSurface.Elements[0].X, 6);
        editor.Undo();
        Assert.Equal(0, editor.ActiveSurface.Elements[0].X, 6);
    }

    [Fact]
    public void Empty_batch_adds_no_history()
    {
        var editor = new DesignEditor();
        using (editor.BeginBatch()) { }
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void History_is_capped()
    {
        var editor = new DesignEditor();
        var a = editor.Add(Box());
        for (var i = 0; i < DesignEditor.MaxHistory + 20; i++) editor.Move(new[] { a.Id }, 1, 0);
        Assert.Equal(DesignEditor.MaxHistory, editor.UndoDepth);
    }

    [Fact]
    public void SetCardSize_and_orientation_keep_elements_and_validate()
    {
        var editor = new DesignEditor();
        editor.Add(Box(name: "A"));
        editor.SetOrientation(CardOrientation.Portrait);
        Assert.Equal(CardOrientation.Portrait, editor.Design.Size.Orientation);
        Assert.Equal(new[] { "A" }, Names(editor));
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.SetCardSize(new CardSize(5, 5)));
        Assert.True(editor.Undo());
        Assert.Equal(CardOrientation.Landscape, editor.Design.Size.Orientation);
    }

    [Fact]
    public void Background_colour_is_validated_and_per_side()
    {
        var editor = new DesignEditor();
        editor.SetBackgroundColor("#102030");
        Assert.Equal("#102030", editor.Design.Front.BackgroundColorHex);
        Assert.Equal("#FFFFFF", editor.Design.Back.BackgroundColorHex);
        Assert.Throws<ArgumentException>(() => editor.SetBackgroundColor("blue"));
    }

    [Fact]
    public void HitTest_returns_topmost_visible_element()
    {
        var editor = new DesignEditor();
        editor.Add(Box(0, 0, 30, 30, "bottom"));
        editor.Add(Box(10, 10, 30, 30, "top"));
        editor.Add(Box(10, 10, 30, 30, "hidden") with { Visible = false });
        Assert.Equal("top", editor.HitTest(15, 15)?.Name);
        Assert.Equal("bottom", editor.HitTest(2, 2)?.Name);
        Assert.Null(editor.HitTest(90, 50));
    }

    [Fact]
    public void Barcode_and_qr_elements_keep_their_settings()
    {
        var editor = new DesignEditor();
        editor.Add(new BarcodeElement { Symbology = BarcodeSymbology.Qr, Content = "HELLO", ErrorCorrection = QrErrorCorrection.High, Width = 20, Height = 20 });
        var qr = Assert.IsType<BarcodeElement>(editor.ActiveSurface.Elements.Single());
        Assert.Equal(BarcodeSymbology.Qr, qr.Symbology);
        Assert.Equal(QrErrorCorrection.High, qr.ErrorCorrection);
        Assert.Equal("barcode", qr.Kind);
    }

    [Fact]
    public void Load_replaces_design_and_resets_history()
    {
        var editor = new DesignEditor();
        editor.Add(Box());
        editor.SwitchSide(CardSide.Back);
        editor.Load(CardDesign.Create(CardSize.Cr100));
        Assert.False(editor.CanUndo);
        Assert.Equal(CardSide.Front, editor.ActiveSide);
        Assert.Equal(CardSize.Cr100, editor.Design.Size);
    }

    [Fact]
    public void Changed_event_fires_for_edits()
    {
        var editor = new DesignEditor();
        var count = 0;
        editor.Changed += (_, _) => count++;
        editor.Add(Box());
        Assert.True(count > 0);
    }
}
