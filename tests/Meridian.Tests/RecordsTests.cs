using System.Collections.Immutable;
using ClosedXML.Excel;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Models;
using Meridian.Core.Records;
using Xunit;

namespace Meridian.Tests;

public class BarcodeValidatorTests
{
    [Theory]
    [InlineData("5901234123457", true)]    // valid EAN-13
    [InlineData("5901234123458", false)]   // wrong check digit
    [InlineData("590123412345", true)]     // 12 digits: check digit will be added
    [InlineData("59012341234", false)]     // wrong length
    [InlineData("59012341234ab", false)]
    public void Ean13_rules(string value, bool valid) =>
        Assert.Equal(valid, BarcodeValidator.Validate(BarcodeSymbology.Ean13, value) is null);

    [Theory]
    [InlineData("96385074", true)]
    [InlineData("96385075", false)]
    [InlineData("9638507", true)]
    public void Ean8_rules(string value, bool valid) =>
        Assert.Equal(valid, BarcodeValidator.Validate(BarcodeSymbology.Ean8, value) is null);

    [Theory]
    [InlineData("036000291452", true)]
    [InlineData("036000291453", false)]
    [InlineData("03600029145", true)]
    public void UpcA_rules(string value, bool valid) =>
        Assert.Equal(valid, BarcodeValidator.Validate(BarcodeSymbology.UpcA, value) is null);

    [Theory]
    [InlineData(BarcodeSymbology.Itf, "1234", true)]
    [InlineData(BarcodeSymbology.Itf, "123", false)]
    [InlineData(BarcodeSymbology.Itf, "12a4", false)]
    [InlineData(BarcodeSymbology.Code39, "ABC-123 $/+%", true)]
    [InlineData(BarcodeSymbology.Code39, "abc", false)]
    [InlineData(BarcodeSymbology.Code128, "Hello-123", true)]
    [InlineData(BarcodeSymbology.Code128, "Gr\u00FC\u00DFe", false)]
    [InlineData(BarcodeSymbology.Qr, "https://example.com/\u2713", true)]
    [InlineData(BarcodeSymbology.Qr, "", false)]
    public void Other_symbologies(BarcodeSymbology symbology, string value, bool valid) =>
        Assert.Equal(valid, BarcodeValidator.Validate(symbology, value) is null);

    [Fact]
    public void Limits_and_check_digit_helper()
    {
        Assert.NotNull(BarcodeValidator.Validate(BarcodeSymbology.Qr, new string('x', 3000)));
        Assert.NotNull(BarcodeValidator.Validate(BarcodeSymbology.Code128, new string('x', 81)));
        Assert.Equal(7, BarcodeValidator.CheckDigit("590123412345"));
        Assert.Equal(4, BarcodeValidator.CheckDigit("9638507"));
        Assert.Equal(2, BarcodeValidator.CheckDigit("03600029145"));
    }

    [Fact]
    public void Validator_agrees_with_the_real_encoder_for_valid_values()
    {
        var svc = new ZXingBarcodeService();
        foreach (var (symbology, value) in new[]
                 {
                     (BarcodeSymbology.Ean13, "5901234123457"), (BarcodeSymbology.Ean8, "96385074"), (BarcodeSymbology.UpcA, "036000291452"),
                     (BarcodeSymbology.Code39, "ABC-123"), (BarcodeSymbology.Itf, "123456"), (BarcodeSymbology.Code128, "Abc-123")
                 })
        {
            Assert.Null(BarcodeValidator.Validate(symbology, value));
            Assert.NotNull(svc.Generate(new BarcodeRequest(value, symbology, 400, 120)));
        }
    }
}

public class WorkbookReaderTests
{
    [Fact]
    public void Lists_sheets_and_reads_the_chosen_one()
    {
        using var dir = new TempDir();
        var path = dir.File("book.xlsx");
        using (var wb = new XLWorkbook())
        {
            var people = wb.Worksheets.Add("People");
            people.Cell(1, 1).Value = "Name"; people.Cell(1, 2).Value = "Id";
            people.Cell(2, 1).Value = "Ann"; people.Cell(2, 2).Value = "007";
            var cars = wb.Worksheets.Add("Cars");
            cars.Cell(1, 1).Value = "Plate";
            cars.Cell(2, 1).Value = "AB-123";
            cars.Cell(3, 1).Value = "CD-456";
            wb.SaveAs(path);
        }

        var sheets = WorkbookReader.ListSheets(path);
        Assert.Equal(new[] { "People", "Cars" }, sheets.Select(s => s.Name));
        Assert.Equal(new[] { 0, 1 }, sheets.Select(s => s.Index));

        var second = WorkbookReader.ReadSheet(path, 1);
        Assert.Equal(new[] { "Plate" }, second.Columns);
        Assert.Equal(2, second.Rows.Count);

        var first = WorkbookReader.ReadSheet(path, 0);
        Assert.Equal("007", first.Rows[0][1]);   // text cell keeps its leading zeros
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkbookReader.ReadSheet(path, 5));
    }

    [Fact]
    public void Csv_is_a_single_sheet()
    {
        using var dir = new TempDir();
        var path = dir.File("a.csv");
        File.WriteAllText(path, "A,B\n1,2\n");
        Assert.Equal("CSV data", Assert.Single(WorkbookReader.ListSheets(path)).Name);
        Assert.Equal("2", WorkbookReader.ReadSheet(path).Rows[0][1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkbookReader.ReadSheet(path, 1));
    }

    [Fact]
    public void Unsupported_types_and_empty_sheets_fail_clearly()
    {
        using var dir = new TempDir();
        var txt = dir.File("a.txt"); File.WriteAllText(txt, "x");
        Assert.Throws<NotSupportedException>(() => WorkbookReader.ListSheets(txt));
        var empty = dir.File("e.csv"); File.WriteAllText(empty, "");
        Assert.Throws<InvalidDataException>(() => WorkbookReader.ReadSheet(empty));
    }
}

public class MappingTests
{
    [Fact]
    public void TextTemplate_finds_and_resolves_tokens()
    {
        Assert.Equal(new[] { "First", "Last" }, TextTemplate.Fields("Hi {{First}} {{ Last }}!"));
        Assert.Equal("Hi Ann Lee!", TextTemplate.Resolve("Hi {{First}} {{ Last }}!", f => f == "First" ? "Ann" : "Lee"));
        Assert.Equal("Hi !", TextTemplate.Resolve("Hi {{Nope}}!", _ => null));
        Assert.Equal("{single} braces stay", TextTemplate.Resolve("{single} braces stay", _ => "x"));
    }

    private static CardDesign DesignWithFields() => new()
    {
        Front = new DesignSurface
        {
            Elements = ImmutableList.Create<DesignElement>(
                new TextElement { BoundField = "Full Name" },
                new TextElement { Text = "ID: {{Employee Id}} / {{full name}}" },
                new ImageElement { BoundField = "Photo" })
        },
        Back = new DesignSurface
        {
            Elements = ImmutableList.Create<DesignElement>(new BarcodeElement { BoundField = "Code" }, new TextElement { Text = "static" })
        }
    };

    [Fact]
    public void Collect_lists_each_field_once_in_order_with_its_use()
    {
        var fields = DesignFields.Collect(DesignWithFields());
        Assert.Equal(new[] { "Full Name", "Employee Id", "Photo", "Code" }, fields.Select(f => f.Name));
        Assert.Equal(BoundFieldUse.Image, fields[2].Use);
        Assert.Equal(BoundFieldUse.Barcode, fields[3].Use);
    }

    [Fact]
    public void AutoMap_ignores_case_spaces_and_punctuation_and_reports_unmapped()
    {
        var fields = new[] { "Full Name", "Employee Id", "Photo", "Code" };
        var columns = new[] { "full_name", "EMPLOYEE-ID", "Picture", "Code" };
        var mapping = ColumnMapping.AutoMap(fields, columns);
        Assert.Equal("full_name", mapping.ColumnFor("full name"));
        Assert.Equal("EMPLOYEE-ID", mapping.ColumnFor("Employee Id"));
        Assert.Null(mapping.ColumnFor("Photo"));
        Assert.Equal(new[] { "Photo" }, mapping.Unmapped(fields, columns));

        var fixedUp = mapping.With("Photo", "Picture");
        Assert.Empty(fixedUp.Unmapped(fields, columns));
        Assert.Null(mapping.ColumnFor("Photo"));                   // the original is unchanged
        Assert.Null(fixedUp.With("Photo", null).ColumnFor("Photo"));
    }
}

public class RecordBinderTests
{
    private static TabularData Table(params string[][] rows) =>
        new(new[] { "Name", "Code", "Photo", "Dept" }, rows);

    private static CardDesign Design() => new()
    {
        Front = new DesignSurface
        {
            Elements = ImmutableList.Create<DesignElement>(
                new TextElement { BoundField = "Name" },
                new TextElement { Text = "Dept: {{Dept}}" },
                new ImageElement { BoundField = "Photo", AssetPath = "default.png" },
                new BarcodeElement { BoundField = "Code", Symbology = BarcodeSymbology.Ean13 })
        },
        Back = new DesignSurface { Elements = ImmutableList.Create<DesignElement>(new TextElement { Text = "static back" }) }
    };

    [Fact]
    public void Binds_text_tokens_barcode_and_image_for_a_good_record()
    {
        using var dir = new TempDir();
        File.WriteAllBytes(dir.File("ann.png"), new byte[] { 1 });
        var table = Table(new[] { "Ann Lee", "5901234123457", "ann.png", "Sales" });
        var card = RecordBinder.Bind(Design(), new ColumnMapping(), RecordBinder.GetRecord(table, 0), dir.Path);

        Assert.Empty(card.Issues);
        var f = card.Design.Front.Elements;
        Assert.Equal("Ann Lee", ((TextElement)f[0]).Text);
        Assert.Equal("Dept: Sales", ((TextElement)f[1]).Text);
        Assert.Equal(dir.File("ann.png"), ((ImageElement)f[2]).AssetPath);
        Assert.Equal("5901234123457", ((BarcodeElement)f[3]).Content);
        Assert.Equal("static back", ((TextElement)card.Design.Back.Elements[0]).Text);
    }

    [Fact]
    public void The_template_design_itself_is_never_modified()
    {
        var design = Design();
        var table = Table(new[] { "Ann", "5901234123457", "", "X" });
        RecordBinder.Bind(design, new ColumnMapping(), RecordBinder.GetRecord(table, 0), null);
        Assert.Equal("Text", ((TextElement)design.Front.Elements[0]).Text);
        Assert.Equal("default.png", ((ImageElement)design.Front.Elements[2]).AssetPath);
    }

    [Fact]
    public void Problems_are_reported_per_field_with_clear_kinds()
    {
        using var dir = new TempDir();
        var table = Table(new[] { "Bob", "5901234123458", "missing.png", "" });
        var card = RecordBinder.Bind(Design(), new ColumnMapping(), RecordBinder.GetRecord(table, 0), dir.Path);

        Assert.Contains(card.Issues, i => i.Kind == BindingIssueKind.InvalidBarcode && i.Field == "Code");
        Assert.Contains(card.Issues, i => i.Kind == BindingIssueKind.ImageNotFound && i.Field == "Photo");
        Assert.Equal("Dept: ", ((TextElement)card.Design.Front.Elements[1]).Text);   // empty optional text is not an error
        Assert.Equal(2, card.Issues.Count);
    }

    [Fact]
    public void Empty_barcode_and_image_values_are_errors_and_clear_the_old_values()
    {
        var table = Table(new[] { "Cy", "", "", "HR" });
        var card = RecordBinder.Bind(Design(), new ColumnMapping(), RecordBinder.GetRecord(table, 0), "C:/photos");
        Assert.Equal(2, card.Issues.Count(i => i.Kind == BindingIssueKind.EmptyValue));
        Assert.Null(((ImageElement)card.Design.Front.Elements[2]).AssetPath);
        Assert.Equal("", ((BarcodeElement)card.Design.Front.Elements[3]).Content);
    }

    [Fact]
    public void Missing_columns_are_reported_once_per_field_and_the_mapping_is_respected()
    {
        var table = new TabularData(new[] { "Person", "EAN" }, new List<string[]> { new[] { "Dee", "5901234123457" } });
        var withoutMapping = RecordBinder.Bind(Design(), new ColumnMapping(), RecordBinder.GetRecord(table, 0), null);
        Assert.Equal(new[] { "Name", "Dept", "Photo", "Code" }.OrderBy(x => x), withoutMapping.Issues
            .Where(i => i.Kind == BindingIssueKind.MissingColumn).Select(i => i.Field).OrderBy(x => x));

        var mapping = new ColumnMapping(new Dictionary<string, string> { ["Name"] = "Person", ["Code"] = "EAN" });
        var mapped = RecordBinder.Bind(Design(), mapping, RecordBinder.GetRecord(table, 0), null);
        Assert.Equal("Dee", ((TextElement)mapped.Design.Front.Elements[0]).Text);
        Assert.Equal("5901234123457", ((BarcodeElement)mapped.Design.Front.Elements[3]).Content);
        Assert.DoesNotContain(mapped.Issues, i => i.Field == "Name" || i.Field == "Code");
    }

    [Theory]
    [InlineData("../secret.png")]
    [InlineData("/etc/passwd")]
    [InlineData("\\\\server\\share\\x.png")]
    [InlineData("//server/share/x.png")]
    [InlineData("C:\\Windows\\x.png")]
    public void Image_values_cannot_escape_the_image_folder(string value)
    {
        using var dir = new TempDir();
        Assert.Null(RecordBinder.SafeImagePath(dir.Path, value));
    }

    [Fact]
    public void Safe_image_paths_stay_inside_the_folder_and_need_a_folder()
    {
        using var dir = new TempDir();
        Assert.Equal(Path.Combine(dir.Path, "sub", "a.png"), RecordBinder.SafeImagePath(dir.Path, Path.Combine("sub", "a.png")));
        Assert.Null(RecordBinder.SafeImagePath(null, "a.png"));
        Assert.Null(RecordBinder.SafeImagePath(" ", "a.png"));

        var table = Table(new[] { "A", "5901234123457", "../x.png", "d" });
        var card = RecordBinder.Bind(Design(), new ColumnMapping(), RecordBinder.GetRecord(table, 0), dir.Path);
        Assert.Contains(card.Issues, i => i.Kind == BindingIssueKind.UnsafeImagePath);
        Assert.Null(((ImageElement)card.Design.Front.Elements[2]).AssetPath);
    }

    [Fact]
    public void GetRecord_rejects_unknown_rows_and_tolerates_short_rows()
    {
        var table = Table(new[] { "OnlyName" });
        Assert.Equal("", RecordBinder.GetRecord(table, 0).Values["Dept"]);
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordBinder.GetRecord(table, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordBinder.GetRecord(table, -1));
    }
}

public class DataCheckTests
{
    private static TabularData Data() => new(new[] { "Name", "Code" }, new List<string[]>
    {
        new[] { "Ann", "5901234123457" }, new[] { "ann ", "BAD" }, new[] { "Cy", "" }, new[] { "", "" }
    });

    [Fact]
    public void Duplicates_are_found_ignoring_case_spaces_and_empty_values()
    {
        var groups = DuplicateFinder.Find(Data(), "name");
        var group = Assert.Single(groups);
        Assert.Equal(new[] { 0, 1 }, group.RecordIndices);
        Assert.Empty(DuplicateFinder.Find(Data(), "Code"));
        Assert.Throws<ArgumentException>(() => DuplicateFinder.Find(Data(), "Nope"));
        Assert.Single(DuplicateFinder.Find(Data(), "Code", ignoreEmpty: false), g => g.Value == "");   // the two empty codes are grouped only when asked
    }

    [Fact]
    public void Run_reports_unmapped_fields_issues_and_duplicates_for_the_selected_records_only()
    {
        var design = new CardDesign
        {
            Front = new DesignSurface
            {
                Elements = ImmutableList.Create<DesignElement>(
                    new TextElement { BoundField = "Name" },
                    new BarcodeElement { BoundField = "Code", Symbology = BarcodeSymbology.Ean13 },
                    new TextElement { BoundField = "Dept" })
            }
        };
        var progress = new System.Collections.Concurrent.ConcurrentQueue<int>();
        var report = DataCheck.Run(design, new ColumnMapping(), Data(), new[] { 0, 1, 2 }, null, "Name", new Progress<int>(progress.Enqueue));

        Assert.Equal(new[] { "Dept" }, report.UnmappedFields);
        Assert.Equal(3, report.RecordsChecked);
        Assert.Contains(report.Issues, i => i.RecordIndex == 1 && i.Kind == BindingIssueKind.InvalidBarcode);
        Assert.Contains(report.Issues, i => i.RecordIndex == 2 && i.Kind == BindingIssueKind.EmptyValue);
        Assert.DoesNotContain(report.Issues, i => i.RecordIndex == 3);
        Assert.False(report.IsClean);
        Assert.Single(report.Duplicates);
    }

    [Fact]
    public void Run_can_be_cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            DataCheck.Run(new CardDesign(), new ColumnMapping(), Data(), null, null, ct: cts.Token));
    }
}

public class BulkGeneratorTests
{
    private sealed class RecordingSink : ICardSink
    {
        public List<int> Written { get; } = new();
        public Func<int, Task>? Hook { get; set; }
        public Task WriteAsync(BoundCard card, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Written.Add(card.RecordIndex);
            return Hook?.Invoke(card.RecordIndex) ?? Task.CompletedTask;
        }
    }

    private static BulkRequest Request(int count, bool skipErrors = true, int badRow = -1)
    {
        var rows = Enumerable.Range(0, count).Select(i => new[] { $"Person {i}", i == badRow ? "BAD" : "5901234123457" }).ToList();
        var design = new CardDesign
        {
            Front = new DesignSurface
            {
                Elements = ImmutableList.Create<DesignElement>(
                    new TextElement { Id = new Guid("11111111-1111-1111-1111-111111111111"), BoundField = "Name" },
                    new BarcodeElement { Id = new Guid("22222222-2222-2222-2222-222222222222"), BoundField = "Code", Symbology = BarcodeSymbology.Ean13 })
            }
        };
        return new BulkRequest(design, new ColumnMapping(), new TabularData(new[] { "Name", "Code" }, rows),
            Enumerable.Range(0, count).ToList(), null, skipErrors);
    }

    [Fact]
    public async Task Generates_every_selected_record_and_reports_progress()
    {
        var sink = new RecordingSink();
        var reports = new System.Collections.Concurrent.ConcurrentQueue<BulkProgress>();
        var report = await new BulkGenerator().RunAsync(Request(5), sink, null, new Progress<BulkProgress>(reports.Enqueue));
        Assert.True(report.IsComplete);
        Assert.Equal(5, report.Succeeded);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, sink.Written);
        SpinWait.SpinUntil(() => reports.Count == 5, 3000);   // Progress<T> posts asynchronously
        Assert.Equal(5, reports.Count);
        Assert.Equal(5, reports.Max(r => r.Done));
    }

    [Fact]
    public async Task Only_the_selected_records_are_generated_in_the_given_order()
    {
        var request = Request(10) with { RecordIndices = new[] { 7, 2, 4 } };
        var sink = new RecordingSink();
        var report = await new BulkGenerator().RunAsync(request, sink);
        Assert.Equal(new[] { 7, 2, 4 }, sink.Written);
        Assert.Equal(3, report.Total);
    }

    [Fact]
    public async Task Records_with_data_problems_are_skipped_and_reported_without_stopping_the_run()
    {
        var sink = new RecordingSink();
        var report = await new BulkGenerator().RunAsync(Request(5, skipErrors: true, badRow: 2), sink);
        Assert.Equal(new[] { 2 }, report.Skipped);
        Assert.Equal(new[] { 0, 1, 3, 4 }, sink.Written);
        Assert.Equal(4, report.Succeeded);
        Assert.False(report.IsComplete);
    }

    [Fact]
    public async Task With_skipping_off_problem_records_are_still_written()
    {
        var sink = new RecordingSink();
        var report = await new BulkGenerator().RunAsync(Request(3, skipErrors: false, badRow: 1), sink);
        Assert.Equal(new[] { 0, 1, 2 }, sink.Written);
        Assert.Empty(report.Skipped);
    }

    [Fact]
    public async Task Sink_failures_and_bad_indices_are_collected_per_record()
    {
        var sink = new RecordingSink { Hook = i => i == 1 ? throw new IOException("disk full") : Task.CompletedTask };
        var request = Request(3) with { RecordIndices = new[] { 0, 1, 2, 99 } };
        var report = await new BulkGenerator().RunAsync(request, sink);
        Assert.Equal(new[] { 1, 99 }, report.Failed.Select(f => f.RecordIndex));
        Assert.Contains("disk full", report.Failed[0].Reason);
        Assert.Equal(new[] { 0, 1, 2 }, sink.Written);   // record 1 reached the sink (and failed there)
        Assert.Equal(2, report.Succeeded);
    }

    [Fact]
    public async Task An_interrupted_run_resumes_from_the_journal_without_repeating_finished_cards()
    {
        using var dir = new TempDir();
        var journal = dir.File("run.journal.json");
        using var cts = new CancellationTokenSource();
        var first = new RecordingSink { Hook = i => { if (i == 3) cts.Cancel(); return Task.CompletedTask; } };

        var interrupted = await new BulkGenerator().RunAsync(Request(8), first, journal, null, cts.Token);
        Assert.True(interrupted.Cancelled);
        Assert.Equal(new[] { 0, 1, 2, 3 }, first.Written);
        Assert.True(File.Exists(journal));

        var second = new RecordingSink();
        var resumed = await new BulkGenerator().RunAsync(Request(8), second, journal);
        Assert.Equal(new[] { 4, 5, 6, 7 }, second.Written);
        Assert.Equal(4, resumed.Resumed);
        Assert.Equal(8, resumed.Succeeded);
        Assert.True(resumed.IsComplete);
        Assert.False(File.Exists(journal));   // finished runs leave nothing behind
    }

    [Fact]
    public async Task A_journal_from_different_input_is_ignored()
    {
        using var dir = new TempDir();
        var journal = dir.File("run.journal.json");
        using var cts = new CancellationTokenSource();
        var first = new RecordingSink { Hook = i => { if (i == 1) cts.Cancel(); return Task.CompletedTask; } };
        await new BulkGenerator().RunAsync(Request(4), first, journal, null, cts.Token);

        var changed = Request(4);
        changed = changed with { Table = new TabularData(changed.Table.Columns, changed.Table.Rows.Select(r => new[] { r[0] + "!", r[1] }).ToList()) };
        var second = new RecordingSink();
        var report = await new BulkGenerator().RunAsync(changed, second, journal);
        Assert.Equal(new[] { 0, 1, 2, 3 }, second.Written);
        Assert.Equal(0, report.Resumed);
    }

    [Fact]
    public async Task A_corrupt_journal_is_ignored_and_incomplete_runs_keep_theirs()
    {
        using var dir = new TempDir();
        var journal = dir.File("run.journal.json");
        File.WriteAllText(journal, "{ broken");
        var sink = new RecordingSink();
        var report = await new BulkGenerator().RunAsync(Request(3, badRow: 1), sink, journal);
        Assert.Equal(new[] { 0, 2 }, sink.Written);
        Assert.True(File.Exists(journal));   // a skipped record means the run is not complete, so progress is kept
        Assert.False(report.IsComplete);
    }
}
