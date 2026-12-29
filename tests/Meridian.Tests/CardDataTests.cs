using System.Collections.Immutable;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Models;
using Meridian.Core.Projects;
using Meridian.Core.Records;
using Xunit;

namespace Meridian.Tests;

public class DataSourceLoaderTests
{
    private static string MakeWorkbook(TempDir dir, string name = "book.xlsx")
    {
        var path = dir.File(name);
        using var wb = new XLWorkbook();
        var people = wb.Worksheets.Add("People");
        people.Cell(1, 1).Value = "Name"; people.Cell(1, 2).Value = "Id";
        people.Cell(2, 1).Value = "Ann"; people.Cell(2, 2).Value = "007";
        var cars = wb.Worksheets.Add("Cars");
        cars.Cell(1, 1).Value = "Plate";
        cars.Cell(2, 1).Value = "AB-123";
        cars.Cell(3, 1).Value = "CD-456";
        wb.SaveAs(path);
        return path;
    }

    [Fact]
    public void Loads_a_csv_file_with_its_columns_and_records()
    {
        using var dir = new TempDir();
        var path = dir.File("people.csv");
        File.WriteAllText(path, "Name,ID\nAnn,001\nBob,002\n");

        var loaded = DataSourceLoader.Load(path);

        Assert.Equal(Path.GetFullPath(path), loaded.Path);
        Assert.Equal(new[] { "Name", "ID" }, loaded.Table.Columns);
        Assert.Equal(2, loaded.Table.Rows.Count);
        Assert.Equal("001", loaded.Table.Rows[0][1]);   // leading zeros survive
        Assert.Single(loaded.Sheets);
        Assert.Equal(0, loaded.SheetIndex);
    }

    [Fact]
    public void Loads_the_chosen_worksheet_and_a_known_sheet_name_wins_over_the_index()
    {
        using var dir = new TempDir();
        var path = MakeWorkbook(dir);

        var byIndex = DataSourceLoader.Load(path, 1);
        Assert.Equal(new[] { "Plate" }, byIndex.Table.Columns);
        Assert.Equal("Cars", byIndex.SheetName);
        Assert.Equal(2, byIndex.Sheets.Count);

        var byName = DataSourceLoader.Load(path, 0, "cars");
        Assert.Equal(1, byName.SheetIndex);
        Assert.Equal(2, byName.Table.Rows.Count);

        var unknownNameFallsBackToIndex = DataSourceLoader.Load(path, 0, "Gone");
        Assert.Equal("People", unknownNameFallsBackToIndex.SheetName);
    }

    [Fact]
    public void A_sheet_number_that_does_not_exist_is_reported()
    {
        using var dir = new TempDir();
        var path = MakeWorkbook(dir);
        var ex = Assert.Throws<DataSourceException>(() => DataSourceLoader.Load(path, 7));
        Assert.Contains("does not exist", ex.Message);
    }

    [Fact]
    public void Missing_unsupported_and_empty_inputs_fail_with_understandable_messages()
    {
        using var dir = new TempDir();

        Assert.Contains("No file", Assert.Throws<DataSourceException>(() => DataSourceLoader.Load("  ")).Message);
        Assert.Contains("not found", Assert.Throws<DataSourceException>(() => DataSourceLoader.Load(dir.File("nope.csv"))).Message);

        var txt = dir.File("a.txt");
        File.WriteAllText(txt, "x");
        Assert.Contains("not a supported file type", Assert.Throws<DataSourceException>(() => DataSourceLoader.Load(txt)).Message);

        var empty = dir.File("empty.csv");
        File.WriteAllText(empty, "");
        Assert.Contains("no data", Assert.Throws<DataSourceException>(() => DataSourceLoader.Load(empty)).Message);
    }

    [Fact]
    public void A_file_with_only_a_header_row_loads_with_zero_records()
    {
        using var dir = new TempDir();
        var path = dir.File("header.csv");
        File.WriteAllText(path, "A,B\n");
        var loaded = DataSourceLoader.Load(path);
        Assert.Equal(new[] { "A", "B" }, loaded.Table.Columns);
        Assert.Empty(loaded.Table.Rows);
    }

    [Fact]
    public async Task LoadAsync_returns_the_same_result_and_honours_cancellation()
    {
        using var dir = new TempDir();
        var path = dir.File("a.csv");
        File.WriteAllText(path, "A\n1\n2\n");
        var loaded = await DataSourceLoader.LoadAsync(path);
        Assert.Equal(2, loaded.Table.Rows.Count);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DataSourceLoader.LoadAsync(path, 0, null, cts.Token));
    }
}

public class DataSourceSettingsTests
{
    [Fact]
    public void Equality_compares_content_and_ignores_the_derived_relative_path()
    {
        var a = new DataSourceSettings { FilePath = "x.csv", RelativePath = "one", Mapping = new() { ["Name"] = "Full name" } };
        var b = new DataSourceSettings { FilePath = "x.csv", RelativePath = "two", Mapping = new() { ["Name"] = "Full name" } };
        var c = b with { Mapping = new() { ["Name"] = "Other" } };
        var d = b with { SheetIndex = 1 };

        Assert.True(a.Equals(b));
        Assert.False(a.Equals(c));
        Assert.False(a.Equals(d));
        Assert.False(a.Equals(null));
    }

    [Fact]
    public void Resolver_prefers_the_stored_path_then_the_path_relative_to_the_project()
    {
        using var dir = new TempDir();
        var projectFile = dir.File("p.meridian");
        var data = dir.File("data.csv");
        File.WriteAllText(data, "A\n1\n");

        Assert.Equal(data, DataSourceResolver.Resolve(new DataSourceSettings { FilePath = data }, projectFile));
        Assert.Equal(data, DataSourceResolver.Resolve(new DataSourceSettings { FilePath = dir.File("old-location.csv"), RelativePath = "data.csv" }, projectFile));
        Assert.Null(DataSourceResolver.Resolve(new DataSourceSettings { FilePath = dir.File("old-location.csv"), RelativePath = "missing.csv" }, projectFile));
        Assert.Null(DataSourceResolver.Resolve(new DataSourceSettings { FilePath = dir.File("old-location.csv"), RelativePath = "data.csv" }, null));
        Assert.Null(DataSourceResolver.Resolve(new DataSourceSettings(), projectFile));
    }

    [Fact]
    public void WithRelativePath_points_from_the_project_folder_to_the_data_file()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.File("proj"));
        Directory.CreateDirectory(dir.File("data"));
        var data = dir.File(Path.Combine("data", "a.csv"));
        File.WriteAllText(data, "A\n");
        var projectFile = dir.File(Path.Combine("proj", "p.meridian"));

        var withRelative = DataSourceResolver.WithRelativePath(new DataSourceSettings { FilePath = data }, projectFile);

        Assert.NotNull(withRelative.RelativePath);
        Assert.Equal(Path.GetFullPath(data), Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projectFile)!, withRelative.RelativePath!)));
        Assert.Null(DataSourceResolver.WithRelativePath(new DataSourceSettings(), projectFile).RelativePath);
    }

    [Fact]
    public void Data_source_settings_round_trip_through_the_project_file()
    {
        using var dir = new TempDir();
        var project = new MeridianProject
        {
            Name = "badge",
            DataSource = new DataSourceSettings
            {
                FilePath = dir.File("people.xlsx"), RelativePath = "people.xlsx", SheetIndex = 2, SheetName = "Staff",
                ImageFolder = dir.File("photos"), Mapping = new() { ["Name"] = "Full name", ["Id"] = "Employee ID" }
            }
        };
        var path = dir.File("badge.meridian");
        ProjectFile.Save(project, path);

        var loaded = ProjectFile.Load(path, dir.File("assets")).Project.DataSource;

        Assert.NotNull(loaded);
        Assert.Equal("people.xlsx", loaded!.RelativePath);
        Assert.Equal(2, loaded.SheetIndex);
        Assert.Equal("Staff", loaded.SheetName);
        Assert.Equal(dir.File("photos"), loaded.ImageFolder);
        Assert.Equal("Employee ID", loaded.Mapping["Id"]);
        Assert.True(project.DataSource.Equals(loaded));
    }

    [Fact]
    public void Projects_written_before_0_1_7_have_no_data_source_and_still_load()
    {
        var json = ProjectSerializer.ToJson(new MeridianProject { Name = "old" });
        var node = JsonNode.Parse(json)!.AsObject();
        Assert.True(node.Remove("dataSource"));

        var project = ProjectSerializer.FromJson(node.ToJsonString());

        Assert.Equal("old", project.Name);
        Assert.Null(project.DataSource);
        Assert.Equal(ProjectFormat.CurrentVersion, project.FormatVersion);
    }
}

public class ProjectSessionDataSourceTests
{
    private static ProjectSession Make(TempDir dir) => new(
        new DesignEditor(),
        new AutosaveManager(dir.File("recovery")),
        new RecentProjectsStore(dir.File("recent.json")),
        dir.File("assets"),
        "1.2.3");

    private static DataSourceSettings Settings(string path) => new() { FilePath = path, Mapping = new() { ["Name"] = "Full name" } };

    [Fact]
    public void Setting_a_data_source_marks_the_project_changed_until_it_is_saved()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        var raised = 0;
        s.DataSourceChanged += (_, _) => raised++;
        Assert.False(s.IsDirty);

        s.SetDataSource(Settings(dir.File("a.csv")));
        Assert.True(s.IsDirty);
        Assert.Equal(1, raised);

        s.SetDataSource(Settings(dir.File("a.csv")));   // same content: nothing changes
        Assert.Equal(1, raised);

        s.SaveAs(dir.File("p.meridian"));
        Assert.False(s.IsDirty);
        s.SetDataSource(null);
        Assert.True(s.IsDirty);
    }

    [Fact]
    public void Saving_stores_the_data_source_with_a_relative_path_and_opening_restores_it_without_marking_changes()
    {
        using var dir = new TempDir();
        var data = dir.File("people.csv");
        File.WriteAllText(data, "A\n1\n");
        var s = Make(dir);
        s.SetDataSource(Settings(data));
        s.SaveAs(dir.File("p.meridian"));

        var onDisk = ProjectFile.Load(dir.File("p.meridian"), dir.File("assets-check")).Project.DataSource;
        Assert.Equal("people.csv", onDisk!.RelativePath);

        var other = Make(dir);
        var replaced = 0;
        other.ProjectReplaced += (_, _) => replaced++;
        other.Open(dir.File("p.meridian"));

        Assert.Equal(1, replaced);
        Assert.Equal(data, other.DataSource!.FilePath);
        Assert.Equal("Full name", other.DataSource.Mapping["Name"]);
        Assert.False(other.IsDirty);
    }

    [Fact]
    public void A_new_project_has_no_data_source()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        s.SetDataSource(Settings(dir.File("a.csv")));
        var replaced = 0;
        s.ProjectReplaced += (_, _) => replaced++;

        s.NewProject();

        Assert.Null(s.DataSource);
        Assert.False(s.IsDirty);
        Assert.Equal(1, replaced);
    }

    [Fact]
    public void Recovered_work_includes_the_data_source()
    {
        using var dir = new TempDir();
        var crashed = Make(dir);
        crashed.SetDataSource(Settings(dir.File("a.csv")));
        Assert.True(crashed.AutosaveIfDirty());

        var fresh = Make(dir);
        var snapshot = Assert.Single(fresh.FindRecoverable());
        fresh.Recover(snapshot);

        Assert.Equal(dir.File("a.csv"), fresh.DataSource!.FilePath);
        Assert.True(fresh.IsDirty);
    }
}

public class CardDataSessionTests
{
    private static ProjectSession Make(TempDir dir) => new(
        new DesignEditor(),
        new AutosaveManager(dir.File("recovery")),
        new RecentProjectsStore(dir.File("recent.json")),
        dir.File("assets"),
        "1.2.3");

    private static string Csv(TempDir dir, string name, string content)
    {
        var path = dir.File(name);
        File.WriteAllText(path, content);
        return path;
    }

    private static TextElement NameText() => new() { Name = "Name", Text = "{{Name}}", X = 5, Y = 5, Width = 30, Height = 8 };

    [Fact]
    public async Task Loading_a_file_fills_the_session_and_records_the_data_source_in_the_project()
    {
        using var dir = new TempDir();
        var session = Make(dir);
        var data = new CardDataSession(session);
        var changed = 0;
        data.Changed += (_, _) => changed++;

        await data.LoadFileAsync(Csv(dir, "p.csv", "Name,ID\nAnn,1\nBob,2\nCy,3\n"));

        Assert.True(data.HasData);
        Assert.Equal(3, data.RecordCount);
        Assert.Equal(new[] { "Name", "ID" }, data.Columns);
        Assert.Equal(dir.File("p.csv"), session.DataSource!.FilePath);
        Assert.True(session.IsDirty);
        Assert.True(changed > 0);
        Assert.Equal(dir.Path, data.EffectiveImageFolder);
    }

    [Fact]
    public async Task Fields_are_matched_automatically_and_manual_choices_are_saved_in_the_project()
    {
        using var dir = new TempDir();
        var session = Make(dir);
        session.Editor.Add(NameText());
        var data = new CardDataSession(session);
        await data.LoadFileAsync(Csv(dir, "p.csv", "Full name,ID\nAnn,1\n"));

        Assert.Equal(MappingStatus.Missing, Assert.Single(data.GetPlan().Entries).Status);

        data.SetColumn("Name", "Full name");

        var entry = Assert.Single(data.GetPlan().Entries);
        Assert.Equal(MappingStatus.Mapped, entry.Status);
        Assert.Equal("Full name", session.DataSource!.Mapping["Name"]);

        data.ResetMapping();
        Assert.Empty(session.DataSource!.Mapping);
    }

    [Fact]
    public async Task Refresh_rereads_the_file_and_keeps_the_position_inside_the_new_range()
    {
        using var dir = new TempDir();
        var path = Csv(dir, "p.csv", "Name\nA\nB\nC\n");
        var data = new CardDataSession(Make(dir));
        await data.LoadFileAsync(path);
        data.SelectRecord(2);

        File.WriteAllText(path, "Name\nA\nB\nC\nD\n");
        await data.RefreshAsync();
        Assert.Equal(4, data.RecordCount);
        Assert.Equal(2, data.CurrentIndex);

        File.WriteAllText(path, "Name\nA\n");
        await data.RefreshAsync();
        Assert.Equal(1, data.RecordCount);
        Assert.Equal(0, data.CurrentIndex);
    }

    [Fact]
    public async Task Choosing_a_new_file_replaces_the_data_and_starts_at_the_first_record()
    {
        using var dir = new TempDir();
        var data = new CardDataSession(Make(dir));
        await data.LoadFileAsync(Csv(dir, "a.csv", "X\n1\n2\n3\n"));
        data.SelectRecord(2);

        await data.LoadFileAsync(Csv(dir, "b.csv", "Y\n9\n8\n"));

        Assert.Equal(new[] { "Y" }, data.Columns);
        Assert.Equal(2, data.RecordCount);
        Assert.Equal(0, data.CurrentIndex);
        Assert.Equal(dir.File("b.csv"), data.SourcePath);
    }

    [Fact]
    public async Task An_invalid_replacement_file_is_reported_and_the_previous_data_stays()
    {
        using var dir = new TempDir();
        var session = Make(dir);
        var data = new CardDataSession(session);
        await data.LoadFileAsync(Csv(dir, "a.csv", "X\n1\n2\n"));

        await Assert.ThrowsAsync<DataSourceException>(() => data.LoadFileAsync(Csv(dir, "notes.txt", "hello")));
        await Assert.ThrowsAsync<DataSourceException>(() => data.LoadFileAsync(Csv(dir, "empty.csv", "")));
        await Assert.ThrowsAsync<DataSourceException>(() => data.LoadFileAsync(dir.File("missing.csv")));

        Assert.Equal(2, data.RecordCount);
        Assert.Equal(dir.File("a.csv"), data.SourcePath);
        Assert.Equal(dir.File("a.csv"), session.DataSource!.FilePath);
    }

    [Fact]
    public async Task Selecting_another_worksheet_reads_it_and_remembers_it_by_name()
    {
        using var dir = new TempDir();
        var path = dir.File("book.xlsx");
        using (var wb = new XLWorkbook())
        {
            wb.Worksheets.Add("People").Cell(1, 1).Value = "Name";
            var cars = wb.Worksheets.Add("Cars");
            cars.Cell(1, 1).Value = "Plate";
            cars.Cell(2, 1).Value = "AB-1";
            wb.SaveAs(path);
        }
        var session = Make(dir);
        var data = new CardDataSession(session);
        await data.LoadFileAsync(path);
        Assert.Equal(2, data.Sheets.Count);

        await data.SelectSheetAsync(1);

        Assert.Equal(new[] { "Plate" }, data.Columns);
        Assert.Equal(1, data.SheetIndex);
        Assert.Equal("Cars", session.DataSource!.SheetName);
    }

    [Fact]
    public async Task Navigation_stays_inside_the_records_and_the_preview_follows_without_touching_the_design()
    {
        using var dir = new TempDir();
        var session = Make(dir);
        session.Editor.Add(NameText());
        var data = new CardDataSession(session);
        await data.LoadFileAsync(Csv(dir, "p.csv", "Name\nAnn\nBob\nCy\n"));
        session.SaveAs(dir.File("proj.meridian"));
        var designBefore = session.Editor.Design;

        var first = data.GetPreview();
        Assert.Equal("Record 1 of 3", $"Record {first.Number} of {first.Total}");
        Assert.Equal("Ann", ((TextElement)first.Card!.Design.Front.Elements[0]).Text);

        data.Next();
        data.Next();
        data.Next();   // already on the last record
        Assert.Equal(2, data.CurrentIndex);
        Assert.Equal("Cy", ((TextElement)data.GetPreview().Card!.Design.Front.Elements[0]).Text);

        data.SelectRecord(-5);
        Assert.Equal(0, data.CurrentIndex);
        data.Previous();
        Assert.Equal(0, data.CurrentIndex);

        Assert.Same(designBefore, session.Editor.Design);
        Assert.Equal("{{Name}}", ((TextElement)session.Editor.Design.Front.Elements[0]).Text);
        Assert.False(session.IsDirty);   // looking at records is not an edit
    }

    [Fact]
    public async Task Opening_a_project_reloads_its_data_and_mapping()
    {
        using var dir = new TempDir();
        var first = Make(dir);
        var firstData = new CardDataSession(first);
        await firstData.LoadFileAsync(Csv(dir, "p.csv", "Full name\nAnn\nBob\n"));
        firstData.SetColumn("Name", "Full name");
        first.SaveAs(dir.File("badge.meridian"));

        var second = Make(dir);
        var secondData = new CardDataSession(second);
        second.Open(dir.File("badge.meridian"));
        await secondData.LastLoad;

        Assert.True(secondData.HasData);
        Assert.Equal(2, secondData.RecordCount);
        Assert.Equal("Full name", secondData.ExplicitMapping.ColumnFor("Name"));
        Assert.Null(secondData.LoadProblem);
        Assert.False(second.IsDirty);
    }

    [Fact]
    public async Task A_missing_data_file_does_not_stop_the_project_from_opening_and_the_reference_survives_saving()
    {
        using var dir = new TempDir();
        var first = Make(dir);
        var firstData = new CardDataSession(first);
        var csv = Csv(dir, "p.csv", "Name\nAnn\n");
        await firstData.LoadFileAsync(csv);
        firstData.SetColumn("Name", "Name");
        first.SaveAs(dir.File("badge.meridian"));
        File.Delete(csv);

        var second = Make(dir);
        var secondData = new CardDataSession(second);
        second.Open(dir.File("badge.meridian"));
        await secondData.LastLoad;

        Assert.False(secondData.HasData);
        Assert.True(secondData.SourceMissing);
        Assert.Contains("not found", secondData.LoadProblem);
        Assert.Equal(csv, secondData.SourcePath);
        Assert.False(second.IsDirty);

        second.Save();
        var saved = ProjectFile.Load(dir.File("badge.meridian"), dir.File("check")).Project.DataSource;
        Assert.Equal(csv, saved!.FilePath);
        Assert.Equal("Name", saved.Mapping["Name"]);
    }

    [Fact]
    public async Task A_moved_project_folder_finds_its_data_through_the_relative_path()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.File("original"));
        Directory.CreateDirectory(dir.File("moved"));
        var csv = Csv(dir, Path.Combine("original", "p.csv"), "Name\nAnn\nBob\n");
        var first = Make(dir);
        var firstData = new CardDataSession(first);
        await firstData.LoadFileAsync(csv);
        first.SaveAs(dir.File(Path.Combine("original", "badge.meridian")));

        File.Move(csv, dir.File(Path.Combine("moved", "p.csv")));
        File.Move(dir.File(Path.Combine("original", "badge.meridian")), dir.File(Path.Combine("moved", "badge.meridian")));

        var second = Make(dir);
        var secondData = new CardDataSession(second);
        second.Open(dir.File(Path.Combine("moved", "badge.meridian")));
        await secondData.LastLoad;

        Assert.True(secondData.HasData);
        Assert.Equal(dir.File(Path.Combine("moved", "p.csv")), secondData.SourcePath);
    }

    [Fact]
    public async Task Starting_a_new_project_or_removing_the_data_detaches_the_spreadsheet()
    {
        using var dir = new TempDir();
        var session = Make(dir);
        var data = new CardDataSession(session);
        await data.LoadFileAsync(Csv(dir, "p.csv", "A\n1\n"));

        data.Clear();
        Assert.False(data.HasData);
        Assert.Null(data.SourcePath);
        Assert.Null(session.DataSource);

        await data.LoadFileAsync(Csv(dir, "p.csv", "A\n1\n"));
        session.NewProject();
        Assert.False(data.HasData);
        Assert.Null(data.SourcePath);
    }

    [Fact]
    public async Task The_image_folder_defaults_to_the_spreadsheet_folder_and_can_be_changed()
    {
        using var dir = new TempDir();
        var session = Make(dir);
        var data = new CardDataSession(session);
        await data.LoadFileAsync(Csv(dir, "p.csv", "A\n1\n"));
        Assert.Equal(dir.Path, data.EffectiveImageFolder);

        data.SetImageFolder(dir.File("photos"));
        Assert.Equal(dir.File("photos"), data.EffectiveImageFolder);
        Assert.Equal(dir.File("photos"), session.DataSource!.ImageFolder);

        data.SetImageFolder(" ");
        Assert.Equal(dir.Path, data.EffectiveImageFolder);
        Assert.Null(session.DataSource!.ImageFolder);
    }

    [Fact]
    public async Task Bulk_requests_need_data_and_use_the_effective_mapping()
    {
        using var dir = new TempDir();
        var session = Make(dir);
        session.Editor.Add(NameText());
        var data = new CardDataSession(session);
        Assert.Throws<DataSourceException>(() => data.CreateBulkRequest(new[] { 0 }, true));

        await data.LoadFileAsync(Csv(dir, "p.csv", "name\nAnn\n"));
        var request = data.CreateBulkRequest(new[] { 0 }, skipRecordsWithErrors: false);

        Assert.Equal("name", request.Mapping.ColumnFor("Name"));   // automatic match is included
        Assert.False(request.SkipRecordsWithErrors);
        Assert.Equal(dir.Path, request.ImageBaseDirectory);
        Assert.Equal("Ann", data.ValueAt(0, "NAME"));
        Assert.Null(data.ValueAt(5, "name"));
        Assert.Null(data.ValueAt(0, "nope"));
    }
}
