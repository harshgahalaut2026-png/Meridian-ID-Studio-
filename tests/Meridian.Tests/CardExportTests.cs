using System.Collections.Immutable;
using System.Text;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Models;
using Meridian.Core.Records;
using Meridian.Core.Rendering;
using Xunit;

namespace Meridian.Tests;

internal static class CardTestData
{
    public static CardDesign Design(params DesignElement[] front) =>
        new() { Front = new DesignSurface { Elements = front.ToImmutableList() } };

    public static CardDesign WithBack(CardDesign design, params DesignElement[] back) =>
        design with { Back = new DesignSurface { Elements = back.ToImmutableList() } };

    public static TextElement Text(string text, string? bound = null) => new() { Name = "t", Text = text, BoundField = bound, Width = 30, Height = 8 };

    public static BarcodeElement Barcode(string field, BarcodeSymbology symbology = BarcodeSymbology.Code128) =>
        new() { Name = "b", Symbology = symbology, BoundField = field, Width = 30, Height = 10 };

    public static TabularData Table(string[] columns, params string[][] rows) => new(columns, rows);

    public static BoundCard Card(CardDesign design, int index = 0) => new(index, design, Array.Empty<BindingIssue>());
}

internal sealed class FakeRenderer : ICardImageRenderer
{
    public List<(CardSide Side, int Dpi, bool Strict)> Calls { get; } = new();

    /// <summary>Called with (design, side, call number); a returned exception is thrown from the render.</summary>
    public Func<CardDesign, CardSide, int, Exception?>? Failure { get; set; }

    public Task<byte[]> RenderPngAsync(CardDesign design, CardSide side, int dpi, bool strict, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Calls.Add((side, dpi, strict));
        var failure = Failure?.Invoke(design, side, Calls.Count);
        if (failure is not null) throw failure;
        var text = design.GetSurface(side).Elements.OfType<TextElement>().FirstOrDefault()?.Text ?? string.Empty;
        return Task.FromResult(Encoding.UTF8.GetBytes($"{side}|{dpi}|{strict}|{text}"));
    }
}

public class MappingPlannerTests
{
    private static CardDesign Sample() => CardTestData.Design(
        CardTestData.Text("{{Name}} works at {{Company}}"),
        CardTestData.Barcode("ID", BarcodeSymbology.Qr),
        new ImageElement { Name = "photo", BoundField = "Photo", Width = 20, Height = 20 });

    [Fact]
    public void Fields_are_matched_by_name_and_the_rest_is_reported_as_missing()
    {
        var columns = new[] { "name", "Employee ID", "company_" };
        var plan = MappingPlanner.Build(Sample(), new ColumnMapping(), columns);

        Assert.Equal(4, plan.Entries.Count);
        var byField = plan.Entries.ToDictionary(e => e.Field);
        Assert.Equal((MappingStatus.AutoMatched, "name"), (byField["Name"].Status, byField["Name"].Column));
        Assert.Equal((MappingStatus.AutoMatched, "company_"), (byField["Company"].Status, byField["Company"].Column));
        Assert.Equal(MappingStatus.Missing, byField["ID"].Status);
        Assert.Equal(MappingStatus.Missing, byField["Photo"].Status);
        Assert.False(plan.IsComplete);
        Assert.Equal(new[] { "ID", "Photo" }, plan.MissingFields);
        Assert.Equal("name", plan.Mapping.ColumnFor("Name"));
        Assert.Null(plan.Mapping.ColumnFor("Photo"));
    }

    [Fact]
    public void Manual_choices_win_and_resolve_to_the_real_column_spelling()
    {
        var columns = new[] { "Name", "Employee ID", "Company", "Photo" };
        var manual = new ColumnMapping().With("ID", "employee id");

        var plan = MappingPlanner.Build(Sample(), manual, columns);

        var id = plan.Entries.Single(e => e.Field == "ID");
        Assert.Equal(MappingStatus.Mapped, id.Status);
        Assert.Equal("Employee ID", id.Column);
        Assert.True(plan.IsComplete);
        Assert.Equal(BoundFieldUse.Barcode, id.Use);
    }

    [Fact]
    public void A_manual_choice_for_a_column_that_is_not_in_this_data_falls_back_to_automatic_matching()
    {
        var plan = MappingPlanner.Build(Sample(), new ColumnMapping().With("Name", "Gone"), new[] { "Name" });
        var name = plan.Entries.Single(e => e.Field == "Name");
        Assert.Equal(MappingStatus.AutoMatched, name.Status);
        Assert.Contains("'Gone'", name.Note);

        var stale = MappingPlanner.Build(Sample(), new ColumnMapping().With("ID", "Gone"), new[] { "Name" });
        var id = stale.Entries.Single(e => e.Field == "ID");
        Assert.Equal(MappingStatus.Missing, id.Status);
        Assert.Contains("'Gone'", id.Note);
    }

    [Fact]
    public void A_design_without_fields_has_an_empty_complete_plan()
    {
        var plan = MappingPlanner.Build(CardTestData.Design(CardTestData.Text("Hello")), new ColumnMapping(), new[] { "A" });
        Assert.False(plan.HasFields);
        Assert.True(plan.IsComplete);
        Assert.Empty(plan.Warnings);
    }

    [Theory]
    [InlineData("Hello {{Name", 1)]
    [InlineData("Hello Name}}", 1)]
    [InlineData("Hello {{}} there", 1)]
    [InlineData("Hello {{Name}}", 0)]
    [InlineData("{{A}} and {{B}}", 0)]
    [InlineData("Single {braces} are fine", 0)]
    public void Incomplete_placeholders_are_reported(string text, int expectedWarnings)
    {
        var plan = MappingPlanner.Build(CardTestData.Design(CardTestData.Text(text)), new ColumnMapping(), new[] { "Name", "A", "B" });
        Assert.Equal(expectedWarnings, plan.Warnings.Count);
    }

    [Fact]
    public void Text_bound_to_a_field_is_not_checked_for_placeholders()
    {
        var plan = MappingPlanner.Build(CardTestData.Design(CardTestData.Text("{{broken", "Name")), new ColumnMapping(), new[] { "Name" });
        Assert.Empty(plan.Warnings);
    }
}

public class RecordPreviewTests
{
    private static readonly string[] Columns = { "Name", "ID", "Photo" };

    private static CardDesign Design() => CardTestData.Design(
        CardTestData.Text("{{Name}}"),
        CardTestData.Barcode("ID", BarcodeSymbology.Ean13),
        new ImageElement { Name = "photo", BoundField = "Photo", Width = 20, Height = 20 });

    private static TabularData Table() => CardTestData.Table(Columns,
        new[] { "Ann", "5901234123457", "" },
        new[] { "", "123", "missing.png" });

    [Fact]
    public void A_record_is_bound_into_a_copy_and_each_field_reports_its_state()
    {
        using var dir = new TempDir();
        var design = Design();
        var plan = MappingPlanner.Build(design, new ColumnMapping(), Columns);

        var preview = RecordPreviewBuilder.Build(design, plan, Table(), 0, dir.Path);

        Assert.True(preview.HasRecord);
        Assert.Equal((1, 2), (preview.Number, preview.Total));
        Assert.Equal("Ann", ((TextElement)preview.Card!.Design.Front.Elements[0]).Text);
        Assert.Equal("{{Name}}", ((TextElement)design.Front.Elements[0]).Text);   // the original design is untouched
        var states = preview.Fields.ToDictionary(f => f.Field, f => f.State);
        Assert.Equal(FieldValueState.Ok, states["Name"]);
        Assert.Equal(FieldValueState.Ok, states["ID"]);
        Assert.Equal(FieldValueState.Empty, states["Photo"]);
        Assert.Equal("5901234123457", preview.Fields.Single(f => f.Field == "ID").Value);
    }

    [Fact]
    public void Missing_values_invalid_barcodes_and_missing_images_are_flagged()
    {
        using var dir = new TempDir();
        var design = Design();
        var plan = MappingPlanner.Build(design, new ColumnMapping(), Columns);

        var preview = RecordPreviewBuilder.Build(design, plan, Table(), 1, dir.Path);

        var states = preview.Fields.ToDictionary(f => f.Field, f => f.State);
        Assert.Equal(FieldValueState.Empty, states["Name"]);       // blank text is allowed but shown
        Assert.Equal(FieldValueState.Invalid, states["ID"]);       // 3 digits are not an EAN-13
        Assert.Equal(FieldValueState.Invalid, states["Photo"]);    // file does not exist
        Assert.True(preview.HasProblems);
        Assert.Contains(preview.Issues, i => i.Kind == BindingIssueKind.InvalidBarcode);
        Assert.Contains(preview.Issues, i => i.Kind == BindingIssueKind.ImageNotFound);
    }

    [Fact]
    public void A_field_without_a_column_is_reported_as_missing()
    {
        var design = CardTestData.Design(CardTestData.Text("{{Nope}}"));
        var plan = MappingPlanner.Build(design, new ColumnMapping(), Columns);

        var preview = RecordPreviewBuilder.Build(design, plan, Table(), 0, null);

        var row = Assert.Single(preview.Fields);
        Assert.Equal(FieldValueState.Missing, row.State);
        Assert.Null(row.Column);
        Assert.True(preview.HasProblems);
    }

    [Fact]
    public void Out_of_range_indices_are_clamped_and_empty_data_has_no_preview()
    {
        var design = Design();
        var plan = MappingPlanner.Build(design, new ColumnMapping(), Columns);

        Assert.Equal(1, RecordPreviewBuilder.Build(design, plan, Table(), 99, null).Index);
        Assert.Equal(0, RecordPreviewBuilder.Build(design, plan, Table(), -3, null).Index);
        Assert.False(RecordPreviewBuilder.Build(design, plan, null, 0, null).HasRecord);
        Assert.False(RecordPreviewBuilder.Build(design, plan, CardTestData.Table(Columns), 0, null).HasRecord);
        Assert.Same(RecordPreview.None, RecordPreviewBuilder.Build(design, plan, null, 0, null));
    }

    [Fact]
    public void Bound_images_resolve_inside_the_image_folder_and_never_outside_it()
    {
        using var dir = new TempDir();
        File.WriteAllBytes(dir.File("ann.png"), new byte[] { 1, 2, 3 });
        var design = CardTestData.Design(new ImageElement { Name = "photo", BoundField = "Photo", Width = 20, Height = 20 });
        var table = CardTestData.Table(new[] { "Photo" }, new[] { "ann.png" }, new[] { "..\\secret.png" }, new[] { "C:\\x.png" });
        var plan = MappingPlanner.Build(design, new ColumnMapping(), table.Columns);

        var ok = RecordPreviewBuilder.Build(design, plan, table, 0, dir.Path);
        Assert.Equal(FieldValueState.Ok, ok.Fields[0].State);
        Assert.Equal(dir.File("ann.png"), ((ImageElement)ok.Card!.Design.Front.Elements[0]).AssetPath);

        Assert.Equal(FieldValueState.Invalid, RecordPreviewBuilder.Build(design, plan, table, 1, dir.Path).Fields[0].State);
        Assert.Equal(FieldValueState.Invalid, RecordPreviewBuilder.Build(design, plan, table, 2, dir.Path).Fields[0].State);
    }
}

public class RecordSelectionTests
{
    [Fact]
    public void Ranges_are_one_based_and_inclusive()
    {
        Assert.Equal(Enumerable.Range(0, 10), RecordSelection.Range(10, null, null));
        Assert.Equal(new[] { 2, 3, 4 }, RecordSelection.Range(10, 3, 5));
        Assert.Equal(new[] { 9 }, RecordSelection.Range(10, 10, null));
        Assert.Equal(new[] { 0 }, RecordSelection.Range(10, null, 1));
    }

    [Theory]
    [InlineData(0, null, null)]
    [InlineData(10, 0, null)]
    [InlineData(10, 11, null)]
    [InlineData(10, null, 11)]
    [InlineData(10, 5, 4)]
    public void Invalid_ranges_are_refused_with_a_message(int total, int? from, int? to) =>
        Assert.False(string.IsNullOrWhiteSpace(Assert.Throws<ArgumentException>(() => RecordSelection.Range(total, from, to)).Message));
}

public class CardRenderMathTests
{
    [Fact]
    public void Pixel_size_follows_the_millimetre_size_and_the_resolution()
    {
        Assert.Equal((1011, 638), CardRenderMath.PixelSize(CardSize.Cr80, 300));
        Assert.Equal((2022, 1275), CardRenderMath.PixelSize(CardSize.Cr80, 600));
        Assert.Equal((100, 50), CardRenderMath.PixelSize(new CardSize(25.4, 12.7), 100));
        Assert.Equal(300 / 25.4, CardRenderMath.PixelsPerMm(300), 6);
    }

    [Fact]
    public void Unsupported_resolutions_and_sizes_are_refused()
    {
        Assert.Equal((1011, 638), CardRenderMath.Validate(CardSize.Cr80, 300));
        Assert.Throws<CardRenderException>(() => CardRenderMath.Validate(CardSize.Cr80, 50));
        Assert.Throws<CardRenderException>(() => CardRenderMath.Validate(CardSize.Cr80, 2400));
        Assert.Throws<CardRenderException>(() => CardRenderMath.Validate(new CardSize(500, 500), 1200));   // far too many pixels
        Assert.Throws<CardRenderException>(() => CardRenderMath.Validate(new CardSize(1, 1), 300));        // invalid card size
    }
}

public class OutputNamerTests
{
    [Theory]
    [InlineData("Ann Lee", "Ann Lee")]
    [InlineData("  Ann   Lee  ", "Ann Lee")]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a_b_c_d_e_f_g_h_i_j")]
    [InlineData("Ann.", "Ann")]
    [InlineData("", "card")]
    [InlineData(null, "card")]
    [InlineData("???", "card")]
    [InlineData("...", "card")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("lpt1", "_lpt1")]
    public void Sanitize_makes_any_value_a_safe_file_name(string? input, string expected) =>
        Assert.Equal(expected, OutputNamer.Sanitize(input));

    [Fact]
    public void Sanitize_limits_the_length_and_removes_control_characters()
    {
        Assert.Equal(OutputNamer.MaxStemLength, OutputNamer.Sanitize(new string('x', 400)).Length);
        Assert.Equal("a_b", OutputNamer.Sanitize("a\tb"));
        Assert.Equal("a_b", OutputNamer.Sanitize("a\nb"));
    }

    [Fact]
    public void Duplicates_in_one_run_get_numbers_ignoring_case()
    {
        using var dir = new TempDir();
        var namer = new OutputNamer(dir.Path);
        var names = new[] { "Ann", "Ann", "ann", "Bob", "Ann" }
            .Select(n => Path.GetFileName(namer.Reserve(n, new[] { "" }, ".png")[0])).ToList();
        Assert.Equal(new[] { "Ann.png", "Ann (2).png", "ann (3).png", "Bob.png", "Ann (4).png" }, names);
    }

    [Fact]
    public void Existing_files_are_never_overwritten_unless_allowed()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("Ann.png"), "old");

        var safe = new OutputNamer(dir.Path);
        Assert.Equal(dir.File("Ann (2).png"), safe.Reserve("Ann", new[] { "" }, ".png")[0]);

        var overwrite = new OutputNamer(dir.Path, overwriteExisting: true);
        Assert.Equal(dir.File("Ann.png"), overwrite.Reserve("Ann", new[] { "" }, ".png")[0]);
        Assert.Equal(dir.File("Ann (2).png"), overwrite.Reserve("Ann", new[] { "" }, ".png")[0]);   // but never twice within one run
    }

    [Fact]
    public void Front_and_back_files_share_one_stem_that_is_free_for_both()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("Ann_back.png"), "old");
        var namer = new OutputNamer(dir.Path);

        var paths = namer.Reserve("Ann", new[] { "_front", "_back" }, ".png");

        Assert.Equal(new[] { dir.File("Ann (2)_front.png"), dir.File("Ann (2)_back.png") }, paths);
    }

    [Fact]
    public void The_fallback_name_is_used_when_the_value_is_unusable()
    {
        using var dir = new TempDir();
        var namer = new OutputNamer(dir.Path);
        Assert.Equal(dir.File("card_0007.png"), namer.Reserve("***", new[] { "" }, ".png", "card_0007")[0]);
    }
}

public class PngCardSinkTests
{
    private static CardDesign FrontOnly() => CardTestData.Design(CardTestData.Text("Ann"));
    private static CardDesign WithBackSide() => CardTestData.WithBack(FrontOnly(), CardTestData.Text("Back text"));

    [Fact]
    public async Task Writes_one_png_per_card_named_after_the_record_and_renders_strictly()
    {
        using var dir = new TempDir();
        var renderer = new FakeRenderer();
        var sink = new PngCardSink(renderer, new CardExportOptions(dir.File("out"), 300), i => i == 0 ? "Ann Lee" : null);

        await sink.WriteAsync(CardTestData.Card(FrontOnly(), 0), CancellationToken.None);
        await sink.WriteAsync(CardTestData.Card(FrontOnly(), 2), CancellationToken.None);

        Assert.Equal("Front|300|True|Ann", File.ReadAllText(dir.File(Path.Combine("out", "Ann Lee.png"))));
        Assert.True(File.Exists(dir.File(Path.Combine("out", "card_0003.png"))));
        Assert.Equal(2, sink.WrittenFiles.Count);
        Assert.All(renderer.Calls, c => Assert.True(c.Strict));
        Assert.Empty(Directory.GetFiles(dir.File("out"), "*.part"));
    }

    [Fact]
    public async Task Duplicate_names_get_numbers()
    {
        using var dir = new TempDir();
        var sink = new PngCardSink(new FakeRenderer(), new CardExportOptions(dir.Path), _ => "Ann");
        await sink.WriteAsync(CardTestData.Card(FrontOnly(), 0), CancellationToken.None);
        await sink.WriteAsync(CardTestData.Card(FrontOnly(), 1), CancellationToken.None);
        Assert.Equal(new[] { "Ann (2).png", "Ann.png" }, Directory.GetFiles(dir.Path).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Front_and_back_are_exported_as_two_files_and_an_empty_back_is_skipped()
    {
        using var dir = new TempDir();
        var renderer = new FakeRenderer();
        var sink = new PngCardSink(renderer, new CardExportOptions(dir.Path, 150, ExportSides.FrontAndBack), i => $"c{i}");

        await sink.WriteAsync(CardTestData.Card(WithBackSide(), 0), CancellationToken.None);
        await sink.WriteAsync(CardTestData.Card(FrontOnly(), 1), CancellationToken.None);

        Assert.Equal("Front|150|True|Ann", File.ReadAllText(dir.File("c0_front.png")));
        Assert.Equal("Back|150|True|Back text", File.ReadAllText(dir.File("c0_back.png")));
        Assert.True(File.Exists(dir.File("c1.png")));       // no back side: a single file without suffix
        Assert.False(File.Exists(dir.File("c1_back.png")));
        Assert.Equal(3, sink.WrittenFiles.Count);
    }

    [Fact]
    public async Task Back_only_renders_the_back_even_when_it_is_empty()
    {
        using var dir = new TempDir();
        var renderer = new FakeRenderer();
        var sink = new PngCardSink(renderer, new CardExportOptions(dir.Path, 300, ExportSides.Back), _ => "x");

        await sink.WriteAsync(CardTestData.Card(FrontOnly(), 0), CancellationToken.None);

        Assert.Equal(CardSide.Back, Assert.Single(renderer.Calls).Side);
        Assert.True(File.Exists(dir.File("x.png")));
    }

    [Fact]
    public async Task A_failing_second_side_removes_the_files_of_that_card_and_reports_the_error()
    {
        using var dir = new TempDir();
        var renderer = new FakeRenderer { Failure = (_, side, _) => side == CardSide.Back ? new CardRenderException("bad back") : null };
        var sink = new PngCardSink(renderer, new CardExportOptions(dir.Path, 300, ExportSides.FrontAndBack), _ => "Ann");

        var ex = await Assert.ThrowsAsync<CardRenderException>(() => sink.WriteAsync(CardTestData.Card(WithBackSide(), 0), CancellationToken.None));

        Assert.Equal("bad back", ex.Message);
        Assert.Empty(Directory.GetFiles(dir.Path));
        Assert.Empty(sink.WrittenFiles);
    }

    [Fact]
    public async Task Cancellation_stops_before_anything_is_written()
    {
        using var dir = new TempDir();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var sink = new PngCardSink(new FakeRenderer(), new CardExportOptions(dir.Path), _ => "Ann");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sink.WriteAsync(CardTestData.Card(FrontOnly(), 0), cts.Token));

        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void HasContent_ignores_hidden_objects()
    {
        Assert.False(PngCardSink.HasContent(new DesignSurface()));
        Assert.False(PngCardSink.HasContent(new DesignSurface { Elements = ImmutableList.Create<DesignElement>(new TextElement { Visible = false }) }));
        Assert.True(PngCardSink.HasContent(new DesignSurface { Elements = ImmutableList.Create<DesignElement>(new TextElement()) }));
    }
}

public class BulkExportTests
{
    private static readonly string[] Columns = { "Name", "ID" };

    // One shared instance: the resume journal is keyed on the design (including element ids), so every run must use the same design.
    private static readonly CardDesign SharedDesign = CardTestData.Design(CardTestData.Text("{{Name}}"), CardTestData.Barcode("ID"));

    private static TabularData Table(params (string Name, string Id)[] rows) =>
        CardTestData.Table(Columns, rows.Select(r => new[] { r.Name, r.Id }).ToArray());

    private static BulkRequest Request(TabularData table, bool skipProblems = true) =>
        new(SharedDesign, new ColumnMapping(), table, Enumerable.Range(0, table.Rows.Count).ToList(), null, skipProblems);

    private static PngCardSink Sink(ICardImageRenderer renderer, string folder, TabularData table) =>
        new(renderer, new CardExportOptions(folder), i => table.Rows[i][0]);

    [Fact]
    public async Task Cards_are_generated_for_valid_records_and_problem_records_are_skipped_and_reported()
    {
        using var dir = new TempDir();
        var table = Table(("Ann", "A1"), ("Bob", "B2"), ("Cy", ""), ("Di", "D4"), ("Ed", "E5"));
        var sink = Sink(new FakeRenderer(), dir.Path, table);
        var progress = new List<BulkProgress>();

        var report = await new BulkGenerator().RunAsync(Request(table), sink, null, new SyncProgress<BulkProgress>(progress.Add));

        Assert.Equal(5, report.Total);
        Assert.Equal(4, report.Succeeded);
        Assert.Equal(new[] { 2 }, report.Skipped);
        Assert.Empty(report.Failed);
        Assert.False(report.Cancelled);
        Assert.Equal(new[] { "Ann.png", "Bob.png", "Di.png", "Ed.png" }, Directory.GetFiles(dir.Path).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(5, progress.Count);
        Assert.Equal(5, progress[^1].Done);
    }

    [Fact]
    public async Task Problem_records_can_be_generated_anyway_when_skipping_is_off()
    {
        using var dir = new TempDir();
        var table = Table(("Ann", "A1"), ("Cy", ""));
        var report = await new BulkGenerator().RunAsync(Request(table, skipProblems: false), Sink(new FakeRenderer(), dir.Path, table));

        Assert.Equal(2, report.Succeeded);
        Assert.Empty(report.Skipped);
        Assert.Equal(2, Directory.GetFiles(dir.Path).Length);
    }

    [Fact]
    public async Task A_record_that_cannot_be_rendered_is_reported_and_the_run_continues()
    {
        using var dir = new TempDir();
        var table = Table(("Ann", "A1"), ("Bob", "B2"), ("Cy", "C3"));
        var renderer = new FakeRenderer
        {
            Failure = (design, _, _) => ((TextElement)design.Front.Elements[0]).Text == "Bob" ? new CardRenderException("image unreadable") : null
        };

        var report = await new BulkGenerator().RunAsync(Request(table), Sink(renderer, dir.Path, table));

        Assert.Equal(2, report.Succeeded);
        var failure = Assert.Single(report.Failed);
        Assert.Equal(1, failure.RecordIndex);
        Assert.Equal("image unreadable", failure.Reason);
        Assert.False(File.Exists(dir.File("Bob.png")));
        Assert.True(File.Exists(dir.File("Cy.png")));
    }

    [Fact]
    public async Task A_range_of_records_can_be_generated()
    {
        using var dir = new TempDir();
        var table = Table(("Ann", "A1"), ("Bob", "B2"), ("Cy", "C3"), ("Di", "D4"));
        var request = Request(table) with { RecordIndices = RecordSelection.Range(table.Rows.Count, 2, 3) };

        var report = await new BulkGenerator().RunAsync(request, Sink(new FakeRenderer(), dir.Path, table));

        Assert.Equal(2, report.Total);
        Assert.Equal(new[] { "Bob.png", "Cy.png" }, Directory.GetFiles(dir.Path).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Cancelling_stops_the_run_and_a_second_run_with_the_journal_continues_where_it_stopped()
    {
        using var dir = new TempDir();
        var table = Table(("Ann", "A1"), ("Bob", "B2"), ("Cy", "C3"), ("Di", "D4"), ("Ed", "E5"));
        var journal = dir.File("run.journal");
        using var cts = new CancellationTokenSource();
        var cancelling = new FakeRenderer
        {
            Failure = (_, _, call) =>
            {
                if (call != 3) return null;
                cts.Cancel();
                return new OperationCanceledException(cts.Token);
            }
        };

        var first = await new BulkGenerator().RunAsync(Request(table), Sink(cancelling, dir.Path, table), journal, null, cts.Token);

        Assert.True(first.Cancelled);
        Assert.Equal(2, first.Succeeded);
        Assert.Equal(2, Directory.GetFiles(dir.Path, "*.png").Length);
        Assert.True(File.Exists(journal));

        var second = await new BulkGenerator().RunAsync(Request(table), Sink(new FakeRenderer(), dir.Path, table), journal);

        Assert.Equal(2, second.Resumed);
        Assert.Equal(5, second.Succeeded);
        Assert.True(second.IsComplete);
        Assert.Equal(5, Directory.GetFiles(dir.Path, "*.png").Length);
        Assert.False(File.Exists(journal));   // a finished run leaves nothing to resume
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public SyncProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }
}
