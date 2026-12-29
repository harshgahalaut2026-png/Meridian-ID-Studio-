using Meridian.Core.Barcode;
using Meridian.Core.Cardholders;
using Meridian.Core.Design;
using Meridian.Core.Imaging;
using Meridian.Core.Projects;
using Meridian.Core.Records;
using Meridian.Data;
using Meridian.Data.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Immutable;
using Xunit;

namespace Meridian.Tests;

public class CardholderTests
{
    private static readonly CardholderField Name = new(1, "Name", FieldType.Text, true, 0);
    private static readonly CardholderField Id = new(2, "ID Number", FieldType.Text, false, 1);
    private static readonly CardholderField Photo = new(3, "Photo", FieldType.Image, false, 2);
    private static readonly CardholderField[] Fields = { Name, Id, Photo };

    private static Cardholder Person(string name, string id = "", string photo = "") =>
        new() { Values = new Dictionary<long, string> { [1] = name, [2] = id, [3] = photo } };

    private static CardDesign Design(params DesignElement[] front) =>
        new() { Front = new DesignSurface { Elements = front.ToImmutableList() } };

    /// <summary>A file with a valid PNG header of the given size (enough for size reading, not for decoding).</summary>
    private static string WritePngHeader(TempDir dir, string name, int width, int height)
    {
        var bytes = new byte[32];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10 }.CopyTo(bytes, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        var path = dir.File(name);
        System.IO.File.WriteAllBytes(path, bytes);
        return path;
    }

    private static async Task<CardholderLibrary> Library(TempDir dir)
    {
        var db = new SqliteDatabase(dir.File("t.db"));
        await new DatabaseMigrator(db, NullLogger<DatabaseMigrator>.Instance).MigrateAsync();
        return new CardholderLibrary(new CardholderRepository(db), new PhotoStore(dir.File("photos")));
    }

    [Theory]
    [InlineData(FieldType.Number, "12.5", true)]
    [InlineData(FieldType.Number, "twelve", false)]
    [InlineData(FieldType.Date, "2004-03-27", true)]
    [InlineData(FieldType.Date, "27/03/2004", false)]
    [InlineData(FieldType.Date, "2025-02-29", false)]
    [InlineData(FieldType.Email, "a.b@example.co.in", true)]
    [InlineData(FieldType.Email, "a@example", false)]
    [InlineData(FieldType.Phone, "+91 98765-43210", true)]
    [InlineData(FieldType.Phone, "call me", false)]
    public void Values_are_validated_by_type(FieldType type, string value, bool valid) =>
        Assert.Equal(valid, CardholderValidator.ValueProblem(new CardholderField(1, "F", type, false, 0), value) is null);

    [Fact]
    public void Required_values_and_field_names_are_checked()
    {
        Assert.NotNull(CardholderValidator.ValueProblem(Name, "   "));
        Assert.Null(CardholderValidator.ValueProblem(Id, ""));
        Assert.NotNull(CardholderValidator.FieldNameProblem("name", Fields));
        Assert.NotNull(CardholderValidator.FieldNameProblem("a|b", Fields));
        Assert.Null(CardholderValidator.FieldNameProblem("Name", Fields, ownId: 1));
    }

    [Fact]
    public async Task Records_can_be_created_edited_duplicated_and_deleted_and_survive_a_reload()
    {
        using var dir = new TempDir();
        var library = await Library(dir);
        await library.AddStandardFieldsAsync();
        await library.AddStandardFieldsAsync();
        Assert.Equal(8, library.Fields.Count);
        var name = library.Fields.First(f => f.Name == "Name").Id;
        var number = library.Fields.First(f => f.Name == "ID Number").Id;

        await Assert.ThrowsAsync<CardholderException>(() => library.SaveAsync(new Cardholder()));
        var saved = await library.SaveAsync(new Cardholder
        {
            Values = new Dictionary<long, string> { [name] = "  Asha Verma ", [number] = "007" },
            Framing = new Dictionary<long, PhotoFraming> { [99] = new(2, 0.5, -0.5) }
        });
        await library.SaveAsync(saved with { Values = new Dictionary<long, string>(saved.Values) { [number] = "008" } });
        var copy = await library.DuplicateAsync(saved);

        var reopened = await Library(dir);
        var all = await reopened.ListAsync();
        Assert.Equal(2, all.Count);
        Assert.Equal("Asha Verma", all[0].ValueOf(name));
        Assert.Equal("008", all[0].ValueOf(number));
        Assert.Equal(new PhotoFraming(2, 0.5, -0.5), all[0].Framing[99]);
        Assert.NotEqual(saved.Id, copy.Id);

        await reopened.DeleteAsync(all[0]);
        Assert.Single(await reopened.ListAsync());
        await Assert.ThrowsAsync<CardholderException>(() => reopened.SaveAsync(all[0]));
    }

    [Fact]
    public async Task Imported_pictures_are_copies_and_a_shared_copy_is_kept_until_nobody_uses_it()
    {
        using var dir = new TempDir();
        var library = await Library(dir);
        var photo = await library.AddFieldAsync("Photo", FieldType.Image, false);
        var original = WritePngHeader(dir, "me.png", 600, 800);
        var before = System.IO.File.ReadAllBytes(original);

        var stored = library.Photos.Import(original);
        var first = await library.SaveAsync(new Cardholder { Values = new Dictionary<long, string> { [photo.Id] = stored } });
        var second = await library.DuplicateAsync(first);

        Assert.Equal(before, System.IO.File.ReadAllBytes(original));
        await library.DeleteAsync(first);
        Assert.True(System.IO.File.Exists(library.Photos.PathOf(stored)));
        await library.DeleteAsync(second);
        Assert.False(System.IO.File.Exists(library.Photos.PathOf(stored)));
        Assert.True(System.IO.File.Exists(original));
    }

    [Fact]
    public void Corrupt_unsupported_and_outside_paths_are_refused()
    {
        using var dir = new TempDir();
        var store = new PhotoStore(dir.File("photos"));
        System.IO.File.WriteAllText(dir.File("bad.png"), "not a picture");
        System.IO.File.WriteAllText(dir.File("a.txt"), "text");
        Assert.Throws<CardholderException>(() => store.Import(dir.File("bad.png")));
        Assert.Throws<CardholderException>(() => store.Import(dir.File("a.txt")));
        Assert.Throws<CardholderException>(() => store.Import(dir.File("missing.png")));
        Assert.Null(store.PathOf("../t.db"));
        Assert.Null(store.PathOf(".."));
    }

    [Fact]
    public void Binding_fills_text_photo_and_barcode_without_changing_the_design()
    {
        using var dir = new TempDir();
        WritePngHeader(dir, "p.png", 600, 800);
        var design = Design(
            new TextElement { BoundField = "Name", X = 1, Y = 1, FontSizePt = 14 },
            new TextElement { Text = "No. {{IDNumber|pad:5}}" },
            new BarcodeElement { BoundField = "ID Number", Symbology = BarcodeSymbology.Qr },
            new ImageElement { BoundField = "Photo" });

        var card = CardholderBinding.Bind(design, Fields, Person("Asha", "42", "p.png"), dir.Path);

        var front = card.Design.Front.Elements;
        Assert.Empty(card.Issues);
        Assert.Equal("Asha", ((TextElement)front[0]).Text);
        Assert.Equal(14, ((TextElement)front[0]).FontSizePt);
        Assert.Equal("No. 00042", ((TextElement)front[1]).Text);
        Assert.Equal("42", ((BarcodeElement)front[2]).Content);
        Assert.Equal(System.IO.Path.GetFullPath(dir.File("p.png")), ((ImageElement)front[3]).AssetPath);
        Assert.Equal("Text", ((TextElement)design.Front.Elements[0]).Text);
    }

    [Fact]
    public void Framing_crops_equally_on_both_axes_inside_the_design_crop()
    {
        using var dir = new TempDir();
        WritePngHeader(dir, "p.png", 600, 800);
        var person = Person("A", photo: "p.png") with { Framing = new Dictionary<long, PhotoFraming> { [3] = new(2) } };

        var image = (ImageElement)CardholderBinding.Bind(
            Design(new ImageElement { BoundField = "Photo", CropLeft = 0.2, CropRight = 0.2 }), Fields, person, dir.Path).Design.Front.Elements[0];

        Assert.Equal(0.35, image.CropLeft, 6);
        Assert.Equal(0.35, image.CropRight, 6);
        Assert.Equal(0.25, image.CropTop, 6);
        Assert.Equal(0.25, image.CropBottom, 6);
    }

    [Fact]
    public void Fallbacks_apply_only_when_the_value_is_missing()
    {
        var design = Design(
            new TextElement { BoundField = "ID Number", FallbackText = "PENDING" },
            new ImageElement { BoundField = "Photo", AssetPath = "placeholder.png", KeepImageWhenEmpty = true });

        var empty = CardholderBinding.Bind(design, Fields, Person("A"), "photos");
        Assert.Equal("PENDING", ((TextElement)empty.Design.Front.Elements[0]).Text);
        Assert.Equal("placeholder.png", ((ImageElement)empty.Design.Front.Elements[1]).AssetPath);
        Assert.Empty(empty.Issues);

        var filled = CardholderBinding.Bind(design, Fields, Person("A", "9"), "photos");
        Assert.Equal("9", ((TextElement)filled.Design.Front.Elements[0]).Text);
    }

    [Fact]
    public void Binding_options_survive_save_load_and_templates_hold_no_cardholder_data()
    {
        using var dir = new TempDir();
        var design = Design(
            new TextElement { BoundField = "Name", FallbackText = "Guest" },
            new ImageElement { BoundField = "Photo", KeepImageWhenEmpty = true });
        var store = new TemplateStore(dir.File("templates"), dir.File("cache"));
        store.Save("staff", design);
        var loaded = store.Load("staff");

        Assert.Equal("Guest", ((TextElement)loaded.Front.Elements[0]).FallbackText);
        Assert.True(((ImageElement)loaded.Front.Elements[1]).KeepImageWhenEmpty);
        var plain = ProjectSerializer.ToJson(new MeridianProject { Design = Design(new TextElement(), new ImageElement()) });
        Assert.DoesNotContain("fallbackText", plain);
        Assert.DoesNotContain("keepImageWhenEmpty", plain);
    }

    [Fact]
    public void Undefined_template_fields_are_reported()
    {
        var design = Design(new TextElement { BoundField = "Blood Group" }, new TextElement { BoundField = "idnumber" });
        Assert.Equal("Blood Group", Assert.Single(CardholderBinding.UndefinedFields(design, Fields)).Name);
    }

    [Fact]
    public void Quality_check_reports_problems_without_changing_anything()
    {
        using var dir = new TempDir();
        WritePngHeader(dir, "small.png", 60, 80);
        var design = Design(
            new TextElement { Name = "Title", Text = "Long title", X = 80, Width = 20 },
            new TextElement { BoundField = "Unknown" },
            new ImageElement { Name = "Photo", BoundField = "Photo", Width = 25, Height = 32 },
            new BarcodeElement { Symbology = BarcodeSymbology.Ean13, Content = "abc" });
        var before = ProjectSerializer.ToJson(new MeridianProject { Design = design, CreatedUtc = default, ModifiedUtc = default });

        var issues = QualityCheck.Run(design, Fields, Person("", photo: "small.png"), dir.Path, t => t.Name == "Title");

        bool Has(QualitySeverity severity, string text) => issues.Any(i => i.Severity == severity && i.Message.Contains(text));
        Assert.True(Has(QualitySeverity.Error, "Name is required"));
        Assert.True(Has(QualitySeverity.Error, "'Unknown'"));
        Assert.True(Has(QualitySeverity.Error, "does not fit"));
        Assert.True(Has(QualitySeverity.Error, "EAN-13"));
        Assert.True(Has(QualitySeverity.Error, "beyond the card edge"));
        Assert.True(Has(QualitySeverity.Warning, "dpi"));
        Assert.Equal(before, ProjectSerializer.ToJson(new MeridianProject { Design = design, CreatedUtc = default, ModifiedUtc = default }));
    }

    [Fact]
    public void Quality_check_flags_missing_photo_and_empty_front_and_passes_a_good_card()
    {
        using var dir = new TempDir();
        var missing = QualityCheck.Run(Design(new ImageElement { BoundField = "Photo" }), Fields, Person("A", photo: "gone.png"), dir.Path);
        Assert.Contains(missing, i => i.Severity == QualitySeverity.Error && i.Message.Contains("not found"));

        var blank = QualityCheck.Run(Design(), Fields, Person("A"), dir.Path);
        Assert.Contains(blank, i => i.Severity == QualitySeverity.Error && i.Side == CardSide.Front);

        var good = QualityCheck.Run(Design(new TextElement { BoundField = "Name" }), Fields, Person("A"), dir.Path);
        Assert.Empty(good);
    }

    [Fact]
    public void Quality_check_treats_what_export_would_refuse_as_errors()
    {
        var issues = QualityCheck.Run(Design(
            new ImageElement { BoundField = "Photo" },
            new BarcodeElement { Symbology = BarcodeSymbology.Qr, Content = "x", ForegroundHex = "#FFFFFF", BackgroundHex = "#FFFFFF" }),
            Fields, Person("A"), "photos");

        Assert.Contains(issues, i => i.Severity == QualitySeverity.Error && i.Message.Contains("no picture"));
        Assert.Contains(issues, i => i.Severity == QualitySeverity.Error && i.Message.StartsWith("barcode:"));
    }

    [Fact]
    public async Task Upgrading_a_version_1_database_keeps_its_data()
    {
        using var dir = new TempDir();
        var db = new SqliteDatabase(dir.File("t.db"));
        var migrator = new DatabaseMigrator(db, NullLogger<DatabaseMigrator>.Instance);
        await migrator.MigrateAsync();
        var datasets = new DatasetRepository(db);
        await datasets.CreateAsync("old", null, new[] { "a" }, new List<string[]> { new[] { "1" } });
        await using (var conn = await db.OpenAsync())
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DROP TABLE card_fields; DROP TABLE cardholders; PRAGMA user_version = 1;";
            await cmd.ExecuteNonQueryAsync();
        }

        await migrator.MigrateAsync();

        Assert.Single(await datasets.ListAsync());
        Assert.Empty(await new CardholderRepository(db).ListAsync());
    }
}
