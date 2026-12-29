using System.Text.RegularExpressions;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Printing;
using Meridian.Core.Rendering;
using Xunit;

namespace Meridian.Tests;

public class SvgCardWriterTests
{
    private static readonly IBarcodeService Barcodes = new ZXingBarcodeService();

    private static SvgResult Write(CardDesign d, bool strict = true, bool transparent = false, CardSide side = CardSide.Front) =>
        SvgCardWriter.Write(d, side, Barcodes, strict, transparent);

    [Fact]
    public void The_svg_is_sized_in_millimetres_and_is_well_formed_xml()
    {
        var svg = Write(CardTestData.Design(CardTestData.Text("a < b & c"))).Svg;
        Assert.Contains("width=\"85.6mm\" height=\"53.98mm\"", svg);
        Assert.Contains("viewBox=\"0 0 85.6 53.98\"", svg);
        var doc = System.Xml.Linq.XDocument.Parse(svg);   // throws when the markup is broken
        Assert.Contains("a &lt; b &amp; c", svg);
        Assert.NotNull(doc.Root);
    }

    [Fact]
    public void Shapes_rotation_and_opacity_are_written()
    {
        var d = CardTestData.Design(
            new ShapeElement { Shape = ShapeKind.Ellipse, X = 5, Y = 5, Width = 20, Height = 10, FillColorHex = "#FF0000", RotationDeg = 30, Opacity = 0.5 },
            new ShapeElement { Shape = ShapeKind.Rectangle, X = 1, Y = 1, Width = 10, Height = 10, FillColorHex = "#8000FF00", CornerRadiusMm = 2 });
        var svg = Write(d).Svg;
        Assert.Contains("<ellipse", svg);
        Assert.Contains("rotate(30 15 10)", svg);
        Assert.Contains("opacity=\"0.5\"", svg);
        Assert.Contains("fill=\"#00FF00\" fill-opacity=\"0.502\"", svg);
        Assert.Contains("rx=\"2\"", svg);
    }

    [Fact]
    public void Transparent_background_leaves_out_the_background_rectangle()
    {
        var d = CardTestData.Design();
        Assert.Contains("fill=\"#FFFFFF\"", Write(d).Svg);
        Assert.DoesNotContain("fill=\"#FFFFFF\"", Write(d, transparent: true).Svg);
    }

    [Fact]
    public void Hidden_objects_are_not_exported()
    {
        var d = CardTestData.Design(new TextElement { Text = "secret", Visible = false, Width = 30, Height = 8 });
        Assert.DoesNotContain("secret", Write(d).Svg);
    }

    [Fact]
    public void Barcodes_become_vector_rectangles_with_the_chosen_colours()
    {
        var d = CardTestData.Design(new BarcodeElement { Symbology = BarcodeSymbology.Qr, Content = "HELLO", X = 5, Y = 5, Width = 20, Height = 20, ForegroundHex = "#112233", BackgroundHex = "#FFFFCC" });
        var svg = Write(d).Svg;
        Assert.Contains("fill=\"#112233\"", svg);
        Assert.Contains("fill=\"#FFFFCC\"", svg);
        Assert.True(Regex.Matches(svg, "<rect ").Count > 20, "a QR code needs many module rectangles");
        System.Xml.Linq.XDocument.Parse(svg);
    }

    [Fact]
    public void An_invalid_barcode_fails_in_strict_mode_and_is_skipped_otherwise()
    {
        var d = CardTestData.Design(new BarcodeElement { Symbology = BarcodeSymbology.Ean13, Content = "123", Width = 30, Height = 10 });
        var ex = Assert.Throws<CardRenderException>(() => Write(d, strict: true));
        Assert.Contains("EAN-13", ex.Message);
        Assert.NotNull(Write(d, strict: false).Svg);
    }

    [Fact]
    public void A_missing_image_fails_strictly_and_warns_otherwise()
    {
        var d = CardTestData.Design(new ImageElement { AssetPath = "Z:\\nope\\missing.png", Width = 20, Height = 20, Name = "photo" });
        Assert.Throws<CardRenderException>(() => Write(d, strict: true));
        var lenient = Write(d, strict: false);
        Assert.Contains(lenient.Warnings, w => w.Contains("photo"));
    }

    [Fact]
    public void Images_are_embedded_and_cropped()
    {
        using var dir = new TempDir();
        var png = Meridian.Core.Imaging.PngEncoder.EncodeBgra(10, 10, new byte[400]);
        File.WriteAllBytes(dir.File("p.png"), png);
        var d = CardTestData.Design(new ImageElement { AssetPath = dir.File("p.png"), Width = 20, Height = 20, CropLeft = 0.1, Fit = ImageFit.Fill });
        var r = Write(d);
        Assert.Contains("data:image/png;base64,", r.Svg);
        Assert.Contains("xMidYMid slice", r.Svg);
        Assert.Contains("viewBox=\"1 0 9 10\"", r.Svg);
        Assert.DoesNotContain(r.Warnings, w => w.Contains("crop"));
        System.Xml.Linq.XDocument.Parse(r.Svg);
    }

    [Fact]
    public void Rich_text_markup_becomes_svg_formatting()
    {
        var d = CardTestData.Design(new TextElement { Text = "Hello <b>bold</b>", RichText = true, Width = 40, Height = 8 });
        var r = Write(d);
        Assert.Contains("<tspan font-weight=\"bold\">bold</tspan>", r.Svg);
        Assert.DoesNotContain("&lt;b&gt;", r.Svg);
        System.Xml.Linq.XDocument.Parse(r.Svg);
    }

    [Fact]
    public void Back_side_is_written_from_the_back_surface()
    {
        var d = CardTestData.WithBack(CardTestData.Design(CardTestData.Text("front")), CardTestData.Text("backtext"));
        Assert.Contains("backtext", Write(d, side: CardSide.Back).Svg);
        Assert.DoesNotContain("front", Write(d, side: CardSide.Back).Svg);
    }

    [Fact]
    public void An_unsupported_card_size_is_refused() =>
        Assert.Throws<CardRenderException>(() => Write(new CardDesign { Size = new CardSize(0, 10) }));
}

public class SheetPlannerTests
{
    private static readonly CardSize Cr80 = CardSize.Cr80;   // 85.6 x 53.98

    [Fact]
    public void Cr80_cards_on_A4_portrait_fit_two_by_four()
    {
        var grid = SheetPlanner.CreateGrid(Cr80, new SheetSettings());   // margins 10, spacing 2
        Assert.Equal(2, grid.Columns);
        Assert.Equal(4, grid.Rows);
        Assert.Equal(8, grid.CardsPerSheet);
        Assert.Equal(210, grid.PageWidthMm);
        Assert.Equal(297, grid.PageHeightMm);
    }

    [Fact]
    public void Printed_trim_boxes_keep_the_exact_card_size_and_stay_inside_the_margins()
    {
        var s = new SheetSettings();
        var grid = SheetPlanner.CreateGrid(Cr80, s);
        foreach (var t in grid.TrimBoxes)
        {
            Assert.Equal(Cr80.WidthMm, t.Width, 6);
            Assert.Equal(Cr80.HeightMm, t.Height, 6);
            Assert.True(t.X >= s.MarginLeftMm - 1e-9 && t.Right <= 210 - s.MarginRightMm + 1e-9);
            Assert.True(t.Y >= s.MarginTopMm - 1e-9 && t.Bottom <= 297 - s.MarginBottomMm + 1e-9);
        }
        // grid is centred: left gap equals right gap
        var left = grid.TrimBoxes.Min(t => t.X);
        var right = 210 - grid.TrimBoxes.Max(t => t.Right);
        Assert.Equal(left, right, 6);
    }

    [Fact]
    public void Cards_never_overlap_and_the_gap_equals_the_spacing()
    {
        var grid = SheetPlanner.CreateGrid(Cr80, new SheetSettings { SpacingXMm = 3, SpacingYMm = 5 });
        Assert.Equal(3, grid.Trim(1, 0).X - grid.Trim(0, 0).Right, 6);
        Assert.Equal(5, grid.Trim(0, 1).Y - grid.Trim(0, 0).Bottom, 6);
    }

    [Fact]
    public void Landscape_swaps_the_page_and_changes_the_count()
    {
        var grid = SheetPlanner.CreateGrid(Cr80, new SheetSettings { Orientation = PaperOrientation.Landscape });
        Assert.Equal(297, grid.PageWidthMm);
        Assert.Equal(3, grid.Columns);   // floor((277+2)/(87.6)) = 3
        Assert.Equal(3, grid.Rows);      // floor((190+2)/(55.98)) = 3
    }

    [Fact]
    public void Paper_given_landscape_or_portrait_is_normalised_by_the_orientation_setting()
    {
        var odd = new PaperSize("odd", 297, 210);   // stored landscape
        var (w, h) = SheetPlanner.PageSize(odd, PaperOrientation.Portrait);
        Assert.Equal((210.0, 297.0), (w, h));
    }

    [Fact]
    public void Scale_changes_the_printed_size_and_the_count()
    {
        var half = SheetPlanner.CreateGrid(Cr80, new SheetSettings { ScalePercent = 50 });
        Assert.Equal(42.8, half.TrimWidthMm, 6);
        Assert.True(half.CardsPerSheet > 8);
    }

    [Fact]
    public void Bleed_grows_each_cell_but_not_the_trim_size()
    {
        var grid = SheetPlanner.CreateGrid(Cr80, new SheetSettings { BleedMm = 3 });
        Assert.Equal(Cr80.WidthMm, grid.TrimWidthMm, 6);
        Assert.Equal(Cr80.WidthMm + 6, grid.CellWidthMm, 6);
    }

    [Fact]
    public void Manual_arrangement_is_checked_against_what_fits()
    {
        var ok = SheetPlanner.CreateGrid(Cr80, new SheetSettings { AutoArrange = false, Columns = 1, Rows = 2 });
        Assert.Equal(2, ok.CardsPerSheet);
        var ex = Assert.Throws<SheetLayoutException>(() => SheetPlanner.CreateGrid(Cr80, new SheetSettings { AutoArrange = false, Columns = 5, Rows = 1 }));
        Assert.Contains("at most 2 x 4", ex.Message);
    }

    [Theory]
    [InlineData(-1.0, 10.0, 100.0, 300, 1)]     // negative margin
    [InlineData(10.0, 10.0, 5.0, 300, 1)]       // scale too small
    [InlineData(10.0, 10.0, 100.0, 20, 1)]      // dpi too low
    [InlineData(10.0, 10.0, 100.0, 300, 0)]     // no copies
    [InlineData(120.0, 120.0, 100.0, 300, 1)]   // margins leave nothing
    public void Invalid_settings_are_rejected_with_a_message(double marginL, double marginT, double scale, int dpi, int copies)
    {
        var s = new SheetSettings { MarginLeftMm = marginL, MarginTopMm = marginT, ScalePercent = scale, Dpi = dpi, Copies = copies };
        Assert.False(string.IsNullOrWhiteSpace(Assert.Throws<SheetLayoutException>(() => SheetPlanner.CreateGrid(Cr80, s)).Message));
    }

    [Fact]
    public void A_card_larger_than_the_paper_gets_an_actionable_error()
    {
        var ex = Assert.Throws<SheetLayoutException>(() => SheetPlanner.CreateGrid(new CardSize(250, 100), new SheetSettings()));
        Assert.Contains("does not fit", ex.Message);
    }

    [Fact]
    public void Custom_paper_dimensions_are_validated()
    {
        Assert.False(PaperSize.Custom(10, 10).IsValid);
        var grid = SheetPlanner.CreateGrid(Cr80, new SheetSettings { Paper = PaperSize.Custom(100, 120), MarginLeftMm = 5, MarginRightMm = 5, MarginTopMm = 5, MarginBottomMm = 5 });
        Assert.Equal(1, grid.Columns);
        Assert.Equal(2, grid.Rows);
    }

    [Fact]
    public void Records_are_split_over_sheets_in_reading_order()
    {
        var s = new SheetSettings();
        var grid = SheetPlanner.CreateGrid(Cr80, s);
        var pages = SheetPlanner.Paginate(10, grid, s);
        Assert.Equal(2, pages.Count);
        Assert.Equal(8, pages[0].Placements.Count);
        Assert.Equal(2, pages[1].Placements.Count);
        Assert.Equal(new[] { 0, 1, 2, 3 }, pages[0].Placements.Take(4).Select(p => p.RecordIndex));
        Assert.Equal((1, 0), (pages[0].Placements[1].Column, pages[0].Placements[1].Row));
        Assert.Equal((0, 1), (pages[0].Placements[2].Column, pages[0].Placements[2].Row));
        Assert.All(pages, p => Assert.Equal(CardSide.Front, p.Side));
    }

    [Fact]
    public void Zero_records_give_no_pages_and_a_selection_keeps_its_original_indices()
    {
        var s = new SheetSettings();
        var grid = SheetPlanner.CreateGrid(Cr80, s);
        Assert.Empty(SheetPlanner.Paginate(0, grid, s));
        var pages = SheetPlanner.Paginate(2, grid, s, new[] { 40, 41 });
        Assert.Equal(new[] { 40, 41 }, pages[0].Placements.Select(p => p.RecordIndex));
    }

    [Fact]
    public void Backs_follow_each_front_sheet_with_mirrored_columns_for_a_long_edge_flip()
    {
        var s = new SheetSettings { PrintBacks = true, Duplex = DuplexMode.LongEdge };
        var grid = SheetPlanner.CreateGrid(Cr80, s);
        var pages = SheetPlanner.Paginate(3, grid, s);
        Assert.Equal(new[] { CardSide.Front, CardSide.Back }, pages.Select(p => p.Side));
        var front = pages[0].Placements.Single(p => p.RecordIndex == 0);
        var back = pages[1].Placements.Single(p => p.RecordIndex == 0);
        Assert.Equal((0, 0), (front.Column, front.Row));
        Assert.Equal((grid.Columns - 1, 0), (back.Column, back.Row));
        // every record appears exactly once on each side
        Assert.Equal(pages[0].Placements.Select(p => p.RecordIndex).OrderBy(x => x), pages[1].Placements.Select(p => p.RecordIndex).OrderBy(x => x));
    }

    [Fact]
    public void A_short_edge_flip_on_portrait_mirrors_rows_instead()
    {
        var s = new SheetSettings { PrintBacks = true, Duplex = DuplexMode.ShortEdge };
        var grid = SheetPlanner.CreateGrid(Cr80, s);
        var pages = SheetPlanner.Paginate(1, grid, s);
        var back = pages[1].Placements.Single();
        Assert.Equal((0, grid.Rows - 1), (back.Column, back.Row));
    }

    [Fact]
    public void Crop_marks_are_four_corners_times_two_lines_and_stay_outside_the_bleed()
    {
        var s = new SheetSettings { CropMarks = true, BleedMm = 3, SpacingXMm = 10, SpacingYMm = 10, MarginLeftMm = 15, MarginRightMm = 15, MarginTopMm = 15, MarginBottomMm = 15 };
        var grid = SheetPlanner.CreateGrid(Cr80, s);
        var lines = SheetPlanner.CropMarkLines(grid, s);
        Assert.Equal(grid.CardsPerSheet * 8, lines.Count);
        var t = grid.Trim(0, 0);
        // top-left horizontal mark ends at the trim x minus max(offset, bleed) = 3 mm
        Assert.Contains(lines, l => Math.Abs(l.Y1 - t.Y) < 1e-9 && Math.Abs(l.X2 - (t.X - 3)) < 1e-9 && Math.Abs(l.X1 - (t.X - 6)) < 1e-9);
        Assert.Empty(SheetPlanner.CropMarkLines(grid, new SheetSettings()));
    }

    [Fact]
    public void Tight_spacing_with_crop_marks_produces_a_warning()
    {
        var s = new SheetSettings { CropMarks = true, SpacingXMm = 0, SpacingYMm = 0 };
        Assert.NotEmpty(SheetPlanner.CreateGrid(Cr80, s).Warnings);
    }

    [Fact]
    public void Registration_marks_are_four_and_centred_on_the_edges()
    {
        var s = new SheetSettings { RegistrationMarks = true, MarginLeftMm = 12, MarginRightMm = 12, MarginTopMm = 12, MarginBottomMm = 12 };
        var grid = SheetPlanner.CreateGrid(Cr80, s);
        var marks = SheetPlanner.RegistrationMarks(grid, s);
        Assert.Equal(4, marks.Count);
        Assert.Contains(marks, m => Math.Abs(m.CenterX - 105) < 1e-9 && Math.Abs(m.CenterY - 6) < 1e-9);
    }

    [Theory]
    [InlineData(150, 1240, 1754)]
    [InlineData(300, 2480, 3508)]
    [InlineData(600, 4961, 7016)]
    public void A4_sheet_pixel_sizes_match_the_dpi(int dpi, int w, int h)
    {
        var grid = SheetPlanner.CreateGrid(Cr80, new SheetSettings());
        Assert.Equal((w, h), SheetPlanner.SheetPixels(grid, dpi));
    }

    [Fact]
    public void Expanding_for_bleed_moves_every_object_and_grows_the_card()
    {
        var d = CardTestData.WithBack(CardTestData.Design(new TextElement { X = 5, Y = 6, Width = 10, Height = 5 }), new ShapeElement { X = 1, Y = 2, Width = 3, Height = 4 });
        var e = BleedDesign.Expand(d, 2);
        Assert.Equal(d.Size.WidthMm + 4, e.Size.WidthMm, 6);
        Assert.Equal(7, e.Front.Elements[0].X);
        Assert.Equal(8, e.Front.Elements[0].Y);
        Assert.Equal(3, e.Back.Elements[0].X);
        Assert.Same(d, BleedDesign.Expand(d, 0));
        Assert.Equal(5, d.Front.Elements[0].X);   // the original is untouched
    }
}

public class BarcodeFeatureTests
{
    private static readonly ZXingBarcodeService Service = new();

    public static IEnumerable<object[]> RoundTripCases() => new[]
    {
        new object[] { BarcodeSymbology.Qr, "https://example.com/card?id=42", "https://example.com/card?id=42" },
        new object[] { BarcodeSymbology.Code128, "MERIDIAN-0042", "MERIDIAN-0042" },
        new object[] { BarcodeSymbology.Code39, "ABC-123", "ABC-123" },
        new object[] { BarcodeSymbology.Ean13, "5901234123457", "5901234123457" },
        new object[] { BarcodeSymbology.Ean8, "96385074", "96385074" },
        new object[] { BarcodeSymbology.UpcA, "036000291452", "036000291452" },
        new object[] { BarcodeSymbology.Itf, "12345670", "12345670" },
        new object[] { BarcodeSymbology.Aztec, "MERIDIAN", "MERIDIAN" },
        new object[] { BarcodeSymbology.DataMatrix, "MERIDIAN-42", "MERIDIAN-42" },
        new object[] { BarcodeSymbology.Pdf417, "MERIDIAN-42", "MERIDIAN-42" },
    };

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void Generated_codes_decode_back_to_their_text(BarcodeSymbology symbology, string text, string expected)
    {
        var square = symbology is BarcodeSymbology.Qr or BarcodeSymbology.DataMatrix or BarcodeSymbology.Aztec;
        var image = Service.Generate(new BarcodeRequest(text, symbology, square ? 400 : 600, square ? 400 : 200, 10));
        var result = Service.Decode(image);
        Assert.NotNull(result);
        Assert.Equal(expected, result!.Text);
    }

    [Fact]
    public void UpcE_with_seven_digits_gets_a_valid_check_digit_and_decodes()
    {
        Assert.Null(BarcodeValidator.Validate(BarcodeSymbology.UpcE, "0123456"));
        var image = Service.Generate(new BarcodeRequest("0123456", BarcodeSymbology.UpcE, 600, 200, 10));
        var decoded = Service.Decode(image);
        Assert.NotNull(decoded);
        Assert.Equal(8, decoded!.Text.Length);
        Assert.StartsWith("0123456", decoded.Text);
        Assert.Null(BarcodeValidator.Validate(BarcodeSymbology.UpcE, decoded.Text));   // the 8-digit form validates too
    }

    [Theory]
    [InlineData("012345", "7 digits")]          // too short
    [InlineData("2123456", "number system")]    // must start with 0 or 1
    [InlineData("01234ab", "digits only")]
    [InlineData("01234560", "check digit")]     // wrong check digit (the right one is 5)
    public void UpcE_input_errors_are_explained(string text, string fragment)
    {
        var problem = BarcodeValidator.Validate(BarcodeSymbology.UpcE, text);
        Assert.NotNull(problem);
        Assert.Contains(fragment, problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UpcE_expands_to_the_known_UpcA_form()
    {
        // 0 123456 -> d6=6 -> 0 12345 0000 6  (manufacturer 012345, product 00006)
        Assert.Equal("01234500006", BarcodeValidator.UpcEToUpcA("0123456"));
        Assert.Equal("04252100000".Length, BarcodeValidator.UpcEToUpcA("0425261").Length);
    }

    [Theory]
    [InlineData(BarcodeSymbology.Ean13, "123", "EAN-13")]
    [InlineData(BarcodeSymbology.Ean13, "5901234123458", "check digit")]
    [InlineData(BarcodeSymbology.Code39, "abc", "")]
    [InlineData(BarcodeSymbology.Itf, "123", "even")]
    [InlineData(BarcodeSymbology.Qr, "", "")]
    public void Invalid_input_yields_a_clear_message(BarcodeSymbology symbology, string text, string fragment)
    {
        var problem = BarcodeValidator.Validate(symbology, text);
        Assert.NotNull(problem);
        Assert.Contains(fragment, problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Colours_are_applied_to_dark_and_light_pixels()
    {
        var source = new RawImage(2, 1, new byte[] { 0, 0, 0, 255, 255, 255, 255, 255 });   // black, white (BGRA)
        var result = BarcodeColors.Apply(source, "#FF0000", "#00FF00");
        Assert.Equal(new byte[] { 0, 0, 255, 255, 0, 255, 0, 255 }, result.Bgra32);
    }

    [Fact]
    public void Default_colours_return_the_same_image_and_empty_background_is_transparent()
    {
        var source = new RawImage(2, 1, new byte[] { 0, 0, 0, 255, 255, 255, 255, 255 });
        Assert.Same(source, BarcodeColors.Apply(source, "#000000", "#FFFFFF"));
        var transparent = BarcodeColors.Apply(source, "#102030", "");
        Assert.Equal(255, transparent.Bgra32[3]);
        Assert.Equal(0, transparent.Bgra32[7]);
    }

    [Fact]
    public void Invalid_colours_raise_a_barcode_error() =>
        Assert.Throws<BarcodeException>(() => BarcodeColors.Apply(new RawImage(1, 1, new byte[4]), "red", "#FFFFFF"));

    [Fact]
    public void Low_contrast_and_inverted_colours_are_flagged()
    {
        Assert.Null(BarcodeColors.ScanWarning("#000000", "#FFFFFF"));
        Assert.NotNull(BarcodeColors.ContrastProblem("#777777", "#888888"));
        Assert.Null(BarcodeColors.ContrastProblem("#FFFFFF", "#000000"));          // inverted: contrast fine, so not blocking
        Assert.NotNull(BarcodeColors.ScanWarning("#FFFFFF", "#000000"));           // ...but warned
        Assert.Null(BarcodeColors.ContrastProblem("#000000", ""));                 // transparent background
    }

    [Fact]
    public void A_recoloured_qr_code_still_decodes()
    {
        var raw = Service.Generate(new BarcodeRequest("COLOUR", BarcodeSymbology.Qr, 300, 300, 4));
        var coloured = BarcodeColors.Apply(raw, "#1A237E", "#FFF9C4");
        Assert.Equal("COLOUR", Service.Decode(coloured)?.Text);
    }

    [Theory]
    [InlineData(BarcodeSymbology.Qr, QrErrorCorrection.Low)]
    [InlineData(BarcodeSymbology.Qr, QrErrorCorrection.Quartile)]
    [InlineData(BarcodeSymbology.Qr, QrErrorCorrection.High)]
    public void Every_qr_error_correction_level_produces_a_readable_code(BarcodeSymbology symbology, QrErrorCorrection level)
    {
        var raw = Service.Generate(new BarcodeRequest("EC-LEVEL", symbology, 300, 300, 4, level));
        Assert.Equal("EC-LEVEL", Service.Decode(raw)?.Text);
    }
}

public class RichTextMarkupTests
{
    [Fact]
    public void Plain_text_passes_through_unchanged()
    {
        var r = RichTextMarkup.Parse("Just text");
        Assert.Equal("Just text", r.PlainText);
        Assert.Single(r.Spans);
        Assert.False(r.Spans[0].Bold);
    }

    [Fact]
    public void Bold_italic_underline_colour_and_size_become_spans_over_the_plain_text()
    {
        var r = RichTextMarkup.Parse("a<b>B</b><i>I</i><u>U</u><color=#FF0000>R</color><size=20>S</size>z");
        Assert.Equal("aBIURSz", r.PlainText);
        Assert.True(r.Spans.Single(s => s.Start == 1).Bold);
        Assert.True(r.Spans.Single(s => s.Start == 2).Italic);
        Assert.True(r.Spans.Single(s => s.Start == 3).Underline);
        Assert.Equal("#FF0000", r.Spans.Single(s => s.Start == 4).ColorHex);
        Assert.Equal(20, r.Spans.Single(s => s.Start == 5).SizePt);
        Assert.False(r.Spans.Single(s => s.Start == 6).Bold);
        Assert.Equal(r.PlainText.Length, r.Spans.Sum(s => s.Length));
    }

    [Fact]
    public void Nested_tags_combine()
    {
        var r = RichTextMarkup.Parse("<b><i>both</i></b>");
        Assert.True(r.Spans[0].Bold && r.Spans[0].Italic);
    }

    [Theory]
    [InlineData("1 < 2 and 3 > 2", "1 < 2 and 3 > 2")]
    [InlineData("<unknown>text</unknown>", "<unknown>text</unknown>")]
    [InlineData("<color=nope>x</color>", "<color=nope>x</color>")]
    [InlineData("<size=0>x</size>", "<size=0>x</size>")]
    [InlineData("</color>stray", "</color>stray")]
    public void Unknown_or_broken_tags_are_kept_as_literal_text(string input, string expected) =>
        Assert.Equal(expected, RichTextMarkup.Parse(input).PlainText);

    [Fact]
    public void A_backslash_escapes_a_literal_angle_bracket() =>
        Assert.Equal("<b>", RichTextMarkup.Parse("\\<b>").PlainText);

    [Fact]
    public void Null_and_empty_are_safe()
    {
        Assert.Equal(string.Empty, RichTextMarkup.Parse(null).PlainText);
        Assert.Equal(string.Empty, RichTextMarkup.Strip(""));
    }
}
