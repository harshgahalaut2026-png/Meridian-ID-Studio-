using Meridian.Core.Design;
using Meridian.Core.Projects;
using Xunit;

namespace Meridian.Tests;

public class LengthUnitTests
{
    [Theory]
    [InlineData(1.0, LengthUnit.Inch, 300, 25.4)]
    [InlineData(300.0, LengthUnit.Pixel, 300, 25.4)]
    [InlineData(600.0, LengthUnit.Pixel, 600, 25.4)]
    [InlineData(85.6, LengthUnit.Millimetre, 300, 85.6)]
    [InlineData(3.375, LengthUnit.Inch, 300, 85.725)]
    public void Values_convert_to_millimetres(double value, LengthUnit unit, int dpi, double expectedMm) =>
        Assert.Equal(expectedMm, LengthUnits.ToMm(value, unit, dpi), 3);

    [Theory]
    [InlineData(LengthUnit.Inch)]
    [InlineData(LengthUnit.Pixel)]
    [InlineData(LengthUnit.Millimetre)]
    public void Conversion_round_trips(LengthUnit unit)
    {
        var mm = 53.98;
        Assert.Equal(mm, LengthUnits.ToMm(LengthUnits.FromMm(mm, unit, 600), unit, 600), 9);
    }

    [Fact]
    public void Pixels_need_a_positive_resolution()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LengthUnits.ToMm(100, LengthUnit.Pixel, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LengthUnits.FromMm(100, LengthUnit.Pixel, -5));
        Assert.Equal(25.4, LengthUnits.ToMm(1, LengthUnit.Inch, 0), 6);   // dpi is irrelevant for inches
    }

    [Fact]
    public void A_size_typed_in_inches_is_accepted_as_a_card_size()
    {
        var ok = CardSize.TryCreate(LengthUnits.ToMm(3.375, LengthUnit.Inch), LengthUnits.ToMm(2.125, LengthUnit.Inch), out var size);
        Assert.True(ok);
        Assert.Equal(85.725, size.WidthMm, 3);
        Assert.False(CardSize.TryCreate(LengthUnits.ToMm(2, LengthUnit.Pixel, 300), 50, out _));   // 0.17 mm is too small
    }
}

public class TemplateStoreTests
{
    private static TemplateStore Make(TempDir dir) => new(dir.File("templates"), dir.File("assets"));

    private static CardDesign Sample() => CardTestData.WithBack(
        CardTestData.Design(new TextElement { Text = "{{Name}}", BoundField = "Name", Width = 40, Height = 8, Opacity = 0.7 }),
        new ShapeElement { Width = 10, Height = 10 }) with { Size = new CardSize(100, 60) };

    [Fact]
    public void A_saved_template_loads_back_with_both_sides_and_the_card_size()
    {
        using var dir = new TempDir();
        var store = Make(dir);
        Assert.Empty(store.List());
        store.Save("Staff badge", Sample());
        Assert.Equal(new[] { "Staff badge" }, store.List());

        var loaded = store.Load("Staff badge");
        Assert.Equal(100, loaded.Size.WidthMm);
        Assert.Equal(60, loaded.Size.HeightMm);
        var text = Assert.IsType<TextElement>(Assert.Single(loaded.Front.Elements));
        Assert.Equal("Name", text.BoundField);
        Assert.Equal(0.7, text.Opacity);
        Assert.IsType<ShapeElement>(Assert.Single(loaded.Back.Elements));
    }

    [Fact]
    public void Saving_over_an_existing_template_needs_explicit_permission()
    {
        using var dir = new TempDir();
        var store = Make(dir);
        store.Save("A", Sample());
        var ex = Assert.Throws<TemplateException>(() => store.Save("A", Sample()));
        Assert.Contains("already exists", ex.Message);
        store.Save("A", CardTestData.Design(), overwrite: true);
        Assert.Empty(store.Load("A").Front.Elements);
    }

    [Fact]
    public void Names_are_sanitised_and_empty_names_are_refused()
    {
        using var dir = new TempDir();
        var store = Make(dir);
        store.Save("a/b:c", Sample());
        Assert.Equal(new[] { "a_b_c" }, store.List());
        Assert.Throws<TemplateException>(() => store.Save("   ", Sample()));
        Assert.Throws<TemplateException>(() => store.Save("???", Sample()));
    }

    [Fact]
    public void Delete_removes_the_template_and_loading_a_missing_one_explains_why()
    {
        using var dir = new TempDir();
        var store = Make(dir);
        store.Save("Temp", Sample());
        store.Delete("Temp");
        Assert.Empty(store.List());
        Assert.Contains("no longer exists", Assert.Throws<TemplateException>(() => store.Load("Temp")).Message);
    }

    [Fact]
    public void A_damaged_template_file_gives_a_template_error_not_a_crash()
    {
        using var dir = new TempDir();
        var store = Make(dir);
        Directory.CreateDirectory(dir.File("templates"));
        File.WriteAllText(dir.File("templates/Broken.meridian"), "not a project");
        Assert.Throws<TemplateException>(() => store.Load("Broken"));
    }

    [Fact]
    public void Templates_are_listed_alphabetically_ignoring_case()
    {
        using var dir = new TempDir();
        var store = Make(dir);
        foreach (var n in new[] { "beta", "Alpha", "gamma" }) store.Save(n, Sample());
        Assert.Equal(new[] { "Alpha", "beta", "gamma" }, store.List());
    }
}
