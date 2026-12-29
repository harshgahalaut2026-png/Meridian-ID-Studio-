using System.Collections.Immutable;
using Meridian.Core.Cardholders;
using Meridian.Core.Design;
using Meridian.Core.Imaging;
using Meridian.Core.Models;
using Meridian.Data;
using Meridian.Data.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Meridian.Tests;

public class Phase3ClosureTests
{
    private static async Task<CardholderLibrary> Library(TempDir dir, string name = "a")
    {
        var db = new SqliteDatabase(dir.File(name + ".db"));
        await new DatabaseMigrator(db, NullLogger<DatabaseMigrator>.Instance).MigrateAsync();
        return new CardholderLibrary(new CardholderRepository(db), new PhotoStore(dir.File(name + "-photos")));
    }

    /// <summary>Only a PNG header: enough for the size checks used by import and backup.</summary>
    private static string Png(TempDir dir, string name)
    {
        var bytes = new byte[32];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10 }.CopyTo(bytes, 0);
        bytes[19] = 10; bytes[23] = 10;
        var path = dir.File(name);
        System.IO.File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Jpeg(byte orientation) => new byte[]
    {
        0xFF, 0xD8,
        0xFF, 0xE1, 0, 34, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
        (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8,  0, 1,  0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0,  0, 0, 0, 0,
        0xFF, 0xC0, 0, 11, 8, 0, 20, 0, 30, 1, 1, 0x11, 0,
        0xFF, 0xD9
    };

    [Theory]
    [InlineData(1, 30, 20)]
    [InlineData(3, 30, 20)]
    [InlineData(6, 20, 30)]
    [InlineData(8, 20, 30)]
    public void Exif_orientation_is_read_and_swaps_the_size(byte orientation, int width, int height)
    {
        Assert.Equal(orientation, ExifOrientation.Read(Jpeg(orientation)));
        Assert.Equal((width, height), ImageSizeReader.TryReadOriented(Jpeg(orientation)));
    }

    [Fact]
    public void Exif_reader_tolerates_truncated_data()
    {
        var data = Jpeg(6);
        for (var length = 0; length < data.Length; length++) ExifOrientation.Read(data.AsSpan(0, length));
    }

    [Fact]
    public void Mapping_is_suggested_and_ambiguity_is_left_to_the_user()
    {
        CardholderField[] fields = { new(1, "Name", FieldType.Text, true, 0), new(2, "ID Number", FieldType.Text, true, 1), new(3, "Phone", FieldType.Phone, false, 2) };
        var result = CardholderImport.Suggest(fields, new[] { "Full Name", "id_number", "Mobile", "Contact" });
        Assert.Equal(0, result[0].Column);
        Assert.Equal(1, result[1].Column);
        Assert.Null(result[2].Column);
        Assert.Contains("Several", result[2].Note);
    }

    [Theory]
    [InlineData("../secret.png", PhotoStatus.NotAllowed)]
    [InlineData("//server/share/a.png", PhotoStatus.NotAllowed)]
    [InlineData("nobody.png", PhotoStatus.Missing)]
    [InlineData("", PhotoStatus.NotGiven)]
    [InlineData("ann", PhotoStatus.Matched)]
    public void Photo_names_are_resolved_safely(string given, PhotoStatus expected)
    {
        using var dir = new TempDir();
        Png(dir, "Ann.png");
        Assert.Equal(expected, CardholderImport.ResolvePhoto(1, given, dir.Path).Status);
    }

    [Fact]
    public async Task Import_adds_rejects_and_updates_without_blanking_saved_values()
    {
        using var dir = new TempDir();
        var library = await Library(dir);
        var name = await library.AddFieldAsync("Name", FieldType.Text, true);
        var id = await library.AddFieldAsync("ID Number", FieldType.Text, true);
        var dept = await library.AddFieldAsync("Department", FieldType.Text, false);
        var photo = await library.AddFieldAsync("Photo", FieldType.Image, false);
        var source = Png(dir, "ann.png");
        var columns = new Dictionary<long, int> { [name.Id] = 0, [id.Id] = 1, [dept.Id] = 2, [photo.Id] = 3 };
        var options = new ImportOptions(columns, dir.Path, id.Id, DuplicatePolicy.Update);
        var table = new TabularData(new[] { "n", "i", "d", "p" }.ToList(), new List<string[]>
        {
            new[] { "Ann", "1", "Art", "ann.png" },
            new[] { "Bob", "1", "", "" },      // same id again
            new[] { "", "2", "", "" }          // required name missing
        });

        var preview = CardholderImport.Preview(library.Fields, table, options, await library.ListAsync());
        Assert.Equal(new[] { ImportAction.Add, ImportAction.Rejected, ImportAction.Rejected }, preview.Select(r => r.Action));
        Assert.Equal(1, (await library.ImportAsync(preview)).Added);
        Assert.True(System.IO.File.Exists(source));

        var second = new TabularData(table.Columns, new List<string[]> { new[] { "Ann Lee", "1", "", "" } });
        var result = await library.ImportAsync(CardholderImport.Preview(library.Fields, second, options, await library.ListAsync()));
        Assert.Equal(1, result.Updated);
        var saved = Assert.Single(await library.ListAsync());
        Assert.Equal("Ann Lee", saved.ValueOf(name.Id));
        Assert.Equal("Art", saved.ValueOf(dept.Id));
        Assert.True(System.IO.File.Exists(library.Photos.PathOf(saved.ValueOf(photo.Id))));
    }

    [Fact]
    public async Task Rename_reorder_remove_and_add_again_keep_values()
    {
        using var dir = new TempDir();
        var library = await Library(dir);
        var name = await library.AddFieldAsync("Name", FieldType.Text, true);
        var dept = await library.AddFieldAsync("Department", FieldType.Text, false);
        await library.SaveAsync(new Cardholder { Values = new Dictionary<long, string> { [name.Id] = "Ann", [dept.Id] = "Art" } });

        await library.RenameFieldAsync(dept.Id, "Team");
        await library.MoveFieldAsync(dept.Id, -1);
        Assert.Equal(new[] { "Team", "Name" }, library.Fields.Select(f => f.Name));

        await library.DeleteFieldAsync(dept.Id);
        var again = await library.AddFieldAsync("Team", FieldType.Text, false);
        Assert.Equal(dept.Id, again.Id);
        Assert.Equal("Art", (await library.ListAsync()).Single().ValueOf(again.Id));

        await library.DeleteFieldAsync(again.Id);
        var other = await library.AddFieldAsync("Team", FieldType.Number, false);
        Assert.NotEqual(dept.Id, other.Id);
    }

    [Fact]
    public async Task Backup_restores_people_and_pictures_on_another_computer()
    {
        using var dir = new TempDir();
        var from = await Library(dir, "from");
        var id = await from.AddFieldAsync("ID Number", FieldType.Text, true);
        var photo = await from.AddFieldAsync("Photo", FieldType.Image, false);
        await from.SaveAsync(new Cardholder
        {
            Values = new Dictionary<long, string> { [id.Id] = "7", [photo.Id] = from.Photos.Import(Png(dir, "p.png")) },
            Framing = new Dictionary<long, PhotoFraming> { [photo.Id] = new(2) }
        });
        var file = dir.File("backup.meridiancards");
        Assert.Empty(await CardholderArchive.ExportAsync(from, file));

        var to = await Library(dir, "to");
        var (first, _) = await CardholderArchive.ImportAsync(to, file, "ID Number", DuplicatePolicy.Skip);
        Assert.Equal(1, first.Added);
        var (second, _) = await CardholderArchive.ImportAsync(to, file, "ID Number", DuplicatePolicy.Skip);
        Assert.Equal(1, second.Skipped);
        var saved = Assert.Single(await to.ListAsync());
        var picture = to.Fields.Single(f => f.Name == "Photo");
        Assert.True(System.IO.File.Exists(to.Photos.PathOf(saved.ValueOf(picture.Id))));
        Assert.Equal(2, saved.Framing[picture.Id].Zoom);
    }

    [Fact]
    public async Task Restore_refuses_a_file_that_is_not_a_backup()
    {
        using var dir = new TempDir();
        var file = dir.File("x.meridiancards");
        await System.IO.File.WriteAllTextAsync(file, "not a zip");
        var library = await Library(dir);
        await Assert.ThrowsAsync<CardholderException>(() => CardholderArchive.ImportAsync(library, file, null, DuplicatePolicy.Skip));
    }

    [Fact]
    public void Design_placeholders_follow_a_renamed_field()
    {
        var design = new CardDesign { Front = new DesignSurface { Elements = ImmutableList.Create<DesignElement>(
            new TextElement { Text = "{{Dept|upper}} {{Department}}" }, new ImageElement { BoundField = "dept" }) } };
        var renamed = DesignFieldRename.Apply(design, "Dept", "Team");
        Assert.Equal("{{Team|upper}} {{Department}}", ((TextElement)renamed.Front.Elements[0]).Text);
        Assert.Equal("Team", ((ImageElement)renamed.Front.Elements[1]).BoundField);
        Assert.Same(design, DesignFieldRename.Apply(design, "Nothing", "Else"));
    }

    [Fact]
    public void Quality_check_reports_what_would_stop_export()
    {
        using var dir = new TempDir();
        var design = new CardDesign { Front = new DesignSurface { Elements = ImmutableList.Create<DesignElement>(
            new ImageElement { AssetPath = Png(dir, "bad.png"), Width = 20, Height = 20 },
            new TextElement { Text = "edge", X = 80, Width = 20 }) } };
        var issues = QualityCheck.Run(design, Array.Empty<CardholderField>(), new Cardholder(), dir.Path, imageProblem: _ => "cannot decode");
        Assert.Contains(issues, i => i.Severity == QualitySeverity.Error && i.Message.Contains("cannot decode"));
        Assert.Contains(issues, i => i.Severity == QualitySeverity.Error && i.Message.Contains("beyond the card edge"));
    }
}
