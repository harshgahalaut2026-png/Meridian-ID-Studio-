using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using Meridian.Core.Design;
using Meridian.Core.Imaging;
using Meridian.Core.Models;
using Meridian.Core.Projects;
using Meridian.Core.Records;
using Meridian.Core.Rendering;
using Meridian.Core.Security;
using Meridian.Core.Spreadsheet;
using Meridian.Data;
using Meridian.Data.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Meridian.Tests;

public class HardeningTests
{
    private static string[] Names(string folder) =>
        Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    [Theory]
    [InlineData("v1.2147483647.AAAAAAAAAAAAAAAAAAAAAA==.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("v1.1000.AAAAAAAAAAAAAAAAAAAAAA==.AA==")]
    public void Unreasonable_password_hash_parameters_are_rejected_without_being_computed(string stored)
    {
        var hasher = new Pbkdf2PasswordHasher(1000);
        Assert.False(hasher.Verify("Abcdefg1", stored));
        Assert.True(hasher.NeedsRehash(stored));
    }

    [Fact]
    public async Task Only_one_of_many_concurrent_initial_admin_inserts_succeeds()
    {
        using var dir = new TempDir();
        var db = new SqliteDatabase(dir.File("t.db"));
        await new DatabaseMigrator(db, NullLogger<DatabaseMigrator>.Instance).MigrateAsync();
        var users = new UserRepository(db);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Task.Run(() => users.CreateFirstAsync("admin" + i, "Admin", "hash", UserRole.Admin))));

        Assert.Single(results, r => r is not null);
        Assert.Equal(1, await users.CountAsync());
    }

    [Fact]
    public async Task A_failing_back_side_keeps_both_previous_files_when_overwriting()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("Ann_front.png"), "old front");
        File.WriteAllText(dir.File("Ann_back.png"), "old back");
        var design = CardTestData.WithBack(CardTestData.Design(CardTestData.Text("front")), CardTestData.Text("back"));
        var renderer = new FakeRenderer { Failure = (_, side, _) => side == CardSide.Back ? new CardRenderException("boom") : null };
        var sink = new PngCardSink(renderer, new CardExportOptions(dir.Path, 300, ExportSides.FrontAndBack, OverwriteExisting: true), _ => "Ann");

        await Assert.ThrowsAsync<CardRenderException>(() => sink.WriteAsync(CardTestData.Card(design), CancellationToken.None));

        Assert.Equal("old front", File.ReadAllText(dir.File("Ann_front.png")));
        Assert.Equal("old back", File.ReadAllText(dir.File("Ann_back.png")));
        Assert.Equal(new[] { "Ann_back.png", "Ann_front.png" }, Names(dir.Path));
    }

    [Fact]
    public async Task Overwriting_both_sides_leaves_no_temporary_or_backup_files()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("Ann_front.png"), "old front");
        var design = CardTestData.WithBack(CardTestData.Design(CardTestData.Text("front")), CardTestData.Text("back"));
        var sink = new PngCardSink(new FakeRenderer(), new CardExportOptions(dir.Path, 300, ExportSides.FrontAndBack, OverwriteExisting: true), _ => "Ann");

        await sink.WriteAsync(CardTestData.Card(design), CancellationToken.None);

        Assert.NotEqual("old front", File.ReadAllText(dir.File("Ann_front.png")));
        Assert.Equal(new[] { "Ann_back.png", "Ann_front.png" }, Names(dir.Path));
    }

    [Fact]
    public async Task Changing_the_resolution_does_not_resume_from_the_old_journal()
    {
        using var dir = new TempDir();
        var table = CardTestData.Table(new[] { "Name" }, new[] { "Ann" }, new[] { "Bob" }, new[] { "Cy" });
        var design = CardTestData.Design(CardTestData.Text("{{Name}}"));
        var request = new BulkRequest(design, new ColumnMapping(), table, new[] { 0, 1, 2 });
        var journal = dir.File("run.journal");
        PngCardSink Sink(ICardImageRenderer r, int dpi) => new(r, new CardExportOptions(dir.Path, dpi), i => table.Rows[i][0]);

        using var cts = new CancellationTokenSource();
        var cancelling = new FakeRenderer
        {
            Failure = (_, _, call) =>
            {
                if (call != 2) return null;
                cts.Cancel();
                return new OperationCanceledException(cts.Token);
            }
        };
        await new BulkGenerator().RunAsync(request, Sink(cancelling, 300), journal, null, cts.Token);

        var second = await new BulkGenerator().RunAsync(request, Sink(new FakeRenderer(), 600), journal);

        Assert.Equal(0, second.Resumed);
        Assert.Equal(3, second.Succeeded);
    }

    [Fact]
    public void A_combined_pdf_is_never_resumed()
    {
        using var dir = new TempDir();
        using var combined = new ExportCardSink(new FakeRenderer(), new CardOutputOptions(dir.Path, CardImageFormat.Pdf), _ => null);
        using var separate = new ExportCardSink(new FakeRenderer(), new CardOutputOptions(dir.Path, CardImageFormat.Pdf, CombinePdf: false), _ => null);
        Assert.False(combined.SupportsResume);
        Assert.True(separate.SupportsResume);
    }

    [Fact]
    public void Repeated_headers_never_produce_two_columns_with_one_name()
    {
        var names = HeaderNormalizer.Normalize(new[] { "A", "A (2)", "A" });
        Assert.Equal(3, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Csv_limits_stop_oversized_input()
    {
        Assert.Throws<InvalidDataException>(() => CsvParser.Parse("a\n1\n2\n3\n", ',', maxRows: 3));
        Assert.Throws<InvalidDataException>(() => CsvParser.Parse("a,b,c\n", ',', maxColumns: 2));
        Assert.Throws<InvalidDataException>(() => CsvParser.Parse("a,b\n1,2\n", ',', maxCells: 3));
    }

    [Fact]
    public void Oversized_import_files_and_workbooks_are_refused()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("big.csv"), new string('x', 100));
        Assert.Throws<InvalidDataException>(() => ImportLimits.CheckFile(dir.File("big.csv"), 10, 1000));

        var xlsx = dir.File("bomb.xlsx");
        using (var zip = ZipFile.Open(xlsx, ZipArchiveMode.Create))
        using (var s = zip.CreateEntry("xl/sharedStrings.xml", CompressionLevel.Optimal).Open())
            s.Write(new byte[100_000]);
        Assert.Throws<InvalidDataException>(() => ImportLimits.CheckFile(xlsx, 1_000_000, 50_000));
    }

    [Fact]
    public void A_csv_saved_in_the_windows_code_page_keeps_accented_letters()
    {
        using var dir = new TempDir();
        File.WriteAllBytes(dir.File("a.csv"), new byte[] { (byte)'N', (byte)'\n', (byte)'J', (byte)'o', (byte)'s', 0xE9 });
        Assert.Equal("Jos\u00e9", CsvText.Read(dir.File("a.csv")).Split('\n')[1]);
    }

    [Fact]
    public void Embedded_images_over_the_total_limit_are_refused_on_save_and_on_open()
    {
        using var dir = new TempDir();
        File.WriteAllBytes(dir.File("a.png"), Enumerable.Repeat((byte)1, 600).ToArray());
        File.WriteAllBytes(dir.File("b.png"), Enumerable.Repeat((byte)2, 600).ToArray());
        var project = new MeridianProject
        {
            Name = "p",
            Design = CardTestData.Design(new ImageElement { AssetPath = dir.File("a.png") }, new ImageElement { AssetPath = dir.File("b.png") })
        };
        var path = dir.File("p.meridian");

        Assert.Throws<ProjectFormatException>(() => ProjectFile.Save(project, path, maxTotalAssetBytes: 1000));
        Assert.False(File.Exists(path));

        ProjectFile.Save(project, path);
        Assert.Throws<ProjectFormatException>(() => ProjectFile.Load(path, dir.File("x"), maxTotalAssetBytes: 1000));
    }

    [Theory]
    [InlineData(9000, 6000, 6000)]
    [InlineData(1000, 800, null)]
    public void Very_large_pictures_are_decoded_smaller(int width, int height, int? expected) =>
        Assert.Equal(expected, ImageLimits.DecodeWidth(width, height));

    [Fact]
    public void Pictures_over_the_pixel_limit_are_refused()
    {
        Assert.NotNull(ImageLimits.Problem(20_000, 20_000));
        Assert.Null(ImageLimits.Problem(4000, 3000));
    }

    [Theory]
    [InlineData("{{Name|upper}}", "ann lee", "ANN LEE")]
    [InlineData("{{Name | title}}", "ANN LEE", "Ann Lee")]
    [InlineData("{{Name|default:N/A}}", "", "N/A")]
    [InlineData("{{Name|pad:5}}", "42", "00042")]
    [InlineData("{{Name|date:dd MMM yyyy}}", "2026-03-04", "04 Mar 2026")]
    [InlineData("{{Name|date:dd MMM yyyy}}", "03/04/2026", "03/04/2026")]
    [InlineData("{{Name|number:0.00}}", "3.5", "3.50")]
    public void Placeholder_filters_format_values(string template, string value, string expected) =>
        Assert.Equal(expected, TextTemplate.Resolve(template, field => field == "Name" ? value : null));

    [Fact]
    public void Filters_do_not_change_field_names_and_unknown_filters_are_not_guessed()
    {
        Assert.Equal(new[] { "First", "Last|shout" }, TextTemplate.Fields("{{First|upper}} {{Last|shout}}"));
    }

    private static BoundCard BindPhoto(string folder, string value) => RecordBinder.Bind(
        CardTestData.Design(new ImageElement { BoundField = "Photo" }), new ColumnMapping(),
        RecordBinder.GetRecord(CardTestData.Table(new[] { "Photo" }, new[] { value }), 0), folder);

    [Theory]
    [InlineData("EMP001")]
    [InlineData("emp001.jpg")]
    public void A_single_matching_photo_is_found_despite_case_or_a_missing_extension(string value)
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("Emp001.jpg"), "x");
        var card = BindPhoto(dir.Path, value);
        var path = ((ImageElement)card.Design.Front.Elements[0]).AssetPath!;
        Assert.Empty(card.Issues);
        Assert.Equal("Emp001.jpg", Path.GetFileName(path), ignoreCase: true);
    }

    [Fact]
    public void Ambiguous_photos_are_never_assigned()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("john_smith.jpg"), "x");
        File.WriteAllText(dir.File("john-smith.png"), "x");
        var card = BindPhoto(dir.Path, "John Smith");
        Assert.Null(((ImageElement)card.Design.Front.Elements[0]).AssetPath);
        Assert.Equal(BindingIssueKind.AmbiguousImage, Assert.Single(card.Issues).Kind);
    }

    [Fact]
    public void Separators_are_not_removed_when_matching_photo_names()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("12-3.jpg"), "x");
        Assert.Equal(BindingIssueKind.ImageNotFound, Assert.Single(BindPhoto(dir.Path, "1-23").Issues).Kind);
    }
}
