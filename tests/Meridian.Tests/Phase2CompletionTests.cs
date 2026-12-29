using System.Collections.Immutable;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Imaging;
using Meridian.Core.Projects;
using Meridian.Core.Rendering;
using Xunit;

namespace Meridian.Tests;

public class Phase2CompletionTests
{
    private static IReadOnlyList<LayoutLine> Layout(string text, double width, bool wrap = true, double spacing = 0) =>
        SpacedTextLayout.Layout(text, Array.Empty<RichSpan>(), width, wrap, spacing, (_, _) => 1);

    private static string Join(LayoutLine line) => string.Concat(line.Glyphs.Select(g => g.Text));

    [Fact]
    public void Layout_wraps_at_spaces_and_keeps_paragraph_breaks()
    {
        var lines = Layout("ab cd ef\ngh", 5);
        Assert.Equal(new[] { "ab cd", "ef", "gh" }, lines.Select(Join));
        Assert.Equal(new[] { false, true, true }, lines.Select(l => l.EndsParagraph));
    }

    [Fact]
    public void Layout_counts_letter_spacing_between_characters_only()
    {
        Assert.Equal(7, Layout("abc", 100, spacing: 2).Single().Width, 6);
        Assert.Equal(new[] { "abcdefgh" }, Layout("abcdefgh", 3).Select(Join));
        Assert.Single(Layout("ab cd ef", 3, wrap: false));
    }

    [Fact]
    public void Layout_attaches_rich_spans_by_offset()
    {
        var parsed = RichTextMarkup.Parse("a<b>bc</b>");
        var line = SpacedTextLayout.Layout(parsed.PlainText, parsed.Spans, 100, true, 0, (_, _) => 1).Single();
        Assert.Equal(new[] { false, true, true }, line.Glyphs.Select(g => g.Span?.Bold ?? false));
    }

    [Theory]
    [InlineData("Jane Doe", false)]
    [InlineData("\u0645\u062d\u0645\u062f", true)]   // Arabic
    [InlineData("\u0928\u092e\u0938\u094d\u0924\u0947", true)]   // Devanagari
    public void Joined_scripts_are_detected(string text, bool expected) =>
        Assert.Equal(expected, SpacedTextLayout.NeedsShaping(text));

    [Fact]
    public void Image_size_is_read_from_headers()
    {
        Assert.Equal((7, 3), ImageSizeReader.TryRead(PngEncoder.EncodeBgra(7, 3, new byte[84])));
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 11, 8, 0, 20, 0, 30, 1, 1, 0x11, 0 };
        Assert.Equal((30, 20), ImageSizeReader.TryRead(jpeg));
        Assert.Null(ImageSizeReader.TryRead(new byte[] { 1, 2, 3, 4 }));
    }

    [Fact]
    public void Values_that_are_not_numbers_never_enter_the_design()
    {
        var editor = new DesignEditor();
        var text = editor.Add(new TextElement { Width = 20, Height = 8 });
        var before = editor.Design;

        Assert.False(editor.SetBounds(text.Id, double.NaN, 0, 10, 10));
        Assert.Equal(0, editor.SetRotation(new[] { text.Id }, double.PositiveInfinity));
        Assert.False(editor.Update(text.Id, e => ((TextElement)e) with { FontSizePt = double.NaN }));
        Assert.Equal(0, editor.Move(new[] { text.Id }, double.NaN, 0));
        Assert.Same(before, editor.Design);
    }

    [Fact]
    public void Resize_snapping_only_moves_the_axes_of_the_handle()
    {
        var options = new SnapOptions(false, true, false, 5, 1);
        var right = SnapEngine.SnapHandle(85.0, 0.5, ResizeHandle.Right, Array.Empty<RectD>(), CardSize.Cr80, options);
        Assert.Equal(0.6, right.Dx, 6);
        Assert.Equal(0, right.Dy);
        Assert.All(right.Guides, g => Assert.True(g.Vertical));
    }

    [Fact]
    public void Transparent_barcode_background_is_kept_with_the_default_foreground()
    {
        var white = new RawImage(1, 1, new byte[] { 255, 255, 255, 255 });
        Assert.Equal(0, BarcodeColors.Apply(white, "#000000", "").Bgra32[3]);
    }

    [Fact]
    public void Svg_drops_characters_that_would_break_the_file()
    {
        var design = CardTestData.Design(new TextElement { Text = "A\u000BB", Width = 40, Height = 8 });
        var svg = SvgCardWriter.Write(design, CardSide.Front, new ZXingBarcodeService(), strict: true).Svg;
        System.Xml.Linq.XDocument.Parse(svg);
        Assert.Contains(">AB</tspan>", svg);
    }

    [Fact]
    public void A_full_design_survives_a_real_project_file()
    {
        using var dir = new TempDir();
        var image = dir.File("photo.png");
        File.WriteAllBytes(image, PngEncoder.EncodeBgra(2, 2, new byte[16]));
        var group = Guid.NewGuid();
        var front = new DesignSurface
        {
            BackgroundColorHex = "#102030",
            VerticalGuidesMm = ImmutableList.Create(12.5),
            HorizontalGuidesMm = ImmutableList.Create(7.0),
            Elements = ImmutableList.Create<DesignElement>(
                new ImageElement { AssetPath = image, Locked = true, CropLeft = 0.1, Fit = ImageFit.Fill },
                new TextElement { Text = "<b>x</b>", RichText = true, LetterSpacingPt = 1.5, LineSpacing = 1.3, AutoSize = true, GroupId = group, RotationDeg = 15 },
                new ShapeElement { Shape = ShapeKind.Ellipse, Visible = false, Opacity = 0.4, GroupId = group })
        };
        var back = new DesignSurface
        {
            Elements = ImmutableList.Create<DesignElement>(new BarcodeElement { Symbology = BarcodeSymbology.Qr, Content = "back", BackgroundHex = "" })
        };
        var path = dir.File("card.meridian");

        ProjectFile.Save(new MeridianProject { Name = "card", Design = new CardDesign { Size = CardSize.A7, Front = front, Back = back } }, path);
        var loaded = ProjectFile.Load(path, dir.File("assets")).Project.Design;

        Assert.Equal(CardSize.A7, loaded.Size);
        Assert.Equal(front.VerticalGuidesMm, loaded.Front.VerticalGuidesMm);
        Assert.Equal(front.HorizontalGuidesMm, loaded.Front.HorizontalGuidesMm);
        Assert.Equal(front.BackgroundColorHex, loaded.Front.BackgroundColorHex);
        var picture = Assert.IsType<ImageElement>(loaded.Front.Elements[0]);
        Assert.True(File.Exists(picture.AssetPath));
        Assert.Equal((ImageElement)front.Elements[0] with { AssetPath = picture.AssetPath }, picture);
        Assert.Equal(front.Elements.Skip(1), loaded.Front.Elements.Skip(1));
        Assert.Equal(back.Elements, loaded.Back.Elements);
    }
}
