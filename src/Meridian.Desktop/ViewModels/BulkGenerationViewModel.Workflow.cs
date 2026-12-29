using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Batch;
using Meridian.Core.Printing;
using Meridian.Core.Rendering;

namespace Meridian.Desktop.ViewModels;

/// <summary>Step navigation, bulk photo matching and the results screen.</summary>
public sealed partial class BulkGenerationViewModel
{
    private const int LastStep = 11;
    private PhotoMatchPlan? _photoPlan;
    private Meridian.Core.Models.TabularData? _photoPlanTable;
    private string? _photoPlanColumn;

    [ObservableProperty] private int _stepIndex;
    [ObservableProperty] private int _previewTab;
    [ObservableProperty] private string _confirmationText = string.Empty;

    [ObservableProperty] private string? _identifierColumn;
    [ObservableProperty] private string? _photoColumn;
    [ObservableProperty] private bool _onlyMissingPhotos = true;
    [ObservableProperty] private string _photoSummary = "Choose the columns, then choose a folder of photos.";
    public ObservableCollection<PhotoRow> PhotoRows { get; } = new();
    [ObservableProperty] private bool _includeSubfolders;
    [ObservableProperty] private int _notProcessedCount;

    [ObservableProperty] private int _totalRecords;
    [ObservableProperty] private int _successCount;
    [ObservableProperty] private int _failedCount;
    [ObservableProperty] private int _fileCount;
    [ObservableProperty] private int _pageCount;
    [ObservableProperty] private ResultRow? _selectedFile;
    public ObservableCollection<ResultRow> CreatedFiles { get; } = new();

    partial void OnStepIndexChanged(int value)
    {
        PreviewTab = value == 8 ? 1 : 0;
        if (value != 9) return;
        try
        {
            var problems = WorkflowProblems();
            if (problems.Count > 0) { ConfirmationText = "Complete these first:\n" + string.Join("\n", problems); return; }
            var r = BuildRequest();
            ConfirmationText = $"Records selected: {r.RecordIndices.Count:N0}\nSides: {Sides}\nResolution: {Dpi} dpi\n" +
                $"PNG: {YesNo(r.Png)}   JPG: {YesNo(r.Jpeg)}   PDF per card: {YesNo(r.PdfPerCard)}\n" +
                $"Combined PDF: {YesNo(r.CombinedPdf)}   Printable sheets: {YesNo(r.Sheets)}\nOutput folder: {(r.OutputRoot.Length == 0 ? "not chosen" : r.OutputRoot)}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ConfirmationText = ex.Message; }
    }

    private static string YesNo(bool value) => value ? "Yes" : "No";

    [RelayCommand] private void NextStep() => StepIndex = Math.Min(LastStep, StepIndex + 1);
    [RelayCommand] private void PreviousStep() => StepIndex = Math.Max(0, StepIndex - 1);

    private CancellationTokenSource? _scanCts;
    private bool _scanIncomplete;
    [ObservableProperty] private bool _isScanning;

    [RelayCommand]
    private async Task MatchPhotosAsync()
    {
        _photoPlan = null;
        PhotoRows.Clear();
        var source = _data.Table;
        var table = CorrectedTable;
        var column = PhotoColumn;
        var id = table?.Columns.ToList().IndexOf(IdentifierColumn ?? string.Empty) ?? -1;
        var photo = table?.Columns.ToList().IndexOf(column ?? string.Empty) ?? -1;
        if (table is null || id < 0 || photo < 0 || id == photo) { ErrorMessage = "Import data, then choose two different columns: identifier and photo."; return; }
        if (_dialogs.PickFolder("Folder of photos to match") is not { } folder) return;
        using var cts = new CancellationTokenSource();
        _scanCts = cts;
        IsScanning = true;
        try
        {
            var progress = new Progress<int>(n => { if (IsScanning) PhotoSummary = $"Scanning: {n:N0} photo(s) found..."; });
            PhotoSummary = "Scanning...";
            var scan = await PhotoScanner.ScanAsync(folder, IncludeSubfolders, progress, cts.Token);
            var plan = PhotoMatcher.Plan(table.Rows.Select(r => id < r.Length ? r[id] : string.Empty).ToList(), scan.Files);
            if (OnlyMissingPhotos)
            {
                var baseFolder = _data.EffectiveImageFolder;
                var absolute = AllowAbsolutePaths;
                var kept = await Task.Run(() => plan.Matches.Where(m =>
                {
                    cts.Token.ThrowIfCancellationRequested();
                    return !PhotoExists(table.Rows[m.RecordIndex], photo, baseFolder, absolute);
                }).ToList(), cts.Token).WaitAsync(cts.Token);
                plan = plan with { Matches = kept };
            }
            if (!ReferenceEquals(source, _data.Table)) { PhotoSummary = "The data changed during the scan. Match again."; return; }
            plan = plan with
            {
                Matches = plan.Matches.Select(m => m.File is not null && scan.Unreadable.Contains(m.File)
                    ? m with { File = null, Status = PhotoMatchStatus.Unreadable } : m).ToList()
            };
            _photoPlan = plan;
            _photoPlanTable = source;
            _photoPlanColumn = column;
            _scanIncomplete = scan.SkippedFolders.Count > 0;
            foreach (var skipped in scan.SkippedFolders) PhotoRows.Add(new PhotoRow("Folder could not be read: " + skipped, null));
            foreach (var m in plan.Matches)
                PhotoRows.Add(new PhotoRow($"Record {m.RecordIndex + 1} ({m.Identifier}): " + m.Status switch
                {
                    PhotoMatchStatus.Matched => Path.GetRelativePath(folder, m.File!),
                    PhotoMatchStatus.NoPhoto => "No photo found",
                    PhotoMatchStatus.SeveralPhotos => "Several photos have this name. Not assigned",
                    PhotoMatchStatus.DuplicateIdentifier => "Identifier is used by more than one record. Not assigned",
                    PhotoMatchStatus.Unreadable => "The photo file cannot be read. Not assigned",
                    _ => "Identifier is empty. Not assigned"
                }, m.File));
            foreach (var f in plan.UnusedFiles) PhotoRows.Add(new PhotoRow("Photo not used by any record: " + Path.GetRelativePath(folder, f), f));
            var ready = plan.Matches.Count(m => m.File is not null);
            PhotoSummary = $"{ready:N0} ready to apply, {plan.Matches.Count - ready:N0} need review. Nothing has changed yet." +
                (_scanIncomplete ? " Some folders could not be read, so duplicates may be hidden there." : string.Empty);
        }
        catch (OperationCanceledException) { PhotoSummary = "Scan cancelled. Nothing has changed."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { ErrorMessage = ex.Message; }
        finally { IsScanning = false; _scanCts = null; }
    }

    [RelayCommand] private void CancelScan() => _scanCts?.Cancel();

    private static bool PhotoExists(string[] row, int column, string? baseFolder, bool allowAbsolute)
    {
        var value = column < row.Length ? row[column].Trim() : string.Empty;
        if (value.Length == 0) return false;
        if (Path.IsPathRooted(value)) return allowAbsolute && File.Exists(value);
        return baseFolder is not null && File.Exists(Path.Combine(baseFolder, value));
    }

    private IReadOnlyList<StepProblem> WorkflowProblems()
    {
        string? layout = null;
        if (PrintSheet)
            try { SheetPlanner.CreateGrid(_project.Editor.Design.Size, BuildSheetSettings()); }
            catch (SheetLayoutException ex) { layout = ex.Message; }
        var design = _project.Editor.Design;
        var sideList = SelectedSides switch { ExportSides.Back => new[] { design.Back }, ExportSides.Front => new[] { design.Front }, _ => new[] { design.Front, design.Back } };
        return WorkflowCheck.Check(new WorkflowState(sideList.Any(PngCardSink.HasContent), _data.HasData,
            _data.HasData ? _data.GetPlan().MissingFields.ToList() : new List<string>(), Records.Count(r => r.IsSelected),
            Png || Jpeg || PdfPerCard || CombinedPdf || PrintSheet, OutputFolder, SelectedSides != ExportSides.Front,
            PngCardSink.HasContent(design.Back), layout));
    }

    [RelayCommand]
    private void ApplyPhotos()
    {
        var table = _data.Table;
        if (_photoPlan is null || table is null || !ReferenceEquals(table, _photoPlanTable) || _photoPlanColumn != PhotoColumn)
        {
            ErrorMessage = "Match photos again before applying."; return;
        }
        var baseFolder = _data.EffectiveImageFolder;
        var changes = _photoPlan.Matches.Where(m => m.File is not null).Select(m =>
        {
            var relative = baseFolder is null ? m.File! : Path.GetRelativePath(baseFolder, m.File!);
            var outside = Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal);
            return (m.RecordIndex, Value: outside ? Path.GetFullPath(m.File!) : relative, Outside: outside);
        }).ToList();
        if (changes.Count == 0) { ErrorMessage = "There are no matched photos to apply."; return; }
        var absolute = changes.Any(c => c.Outside);
        var note = (_scanIncomplete ? "\n\nSome folders could not be read. Check for duplicates there." : string.Empty) + (absolute ? "\n\nSome photos are outside the current photo folder, so full photo paths will be allowed." : string.Empty);
        if (!_dialogs.Confirm("Apply photos", $"Set the photo for {changes.Count:N0} record(s)? The spreadsheet file is not changed.{note}")) return;
        try
        {
            foreach (var (index, value, _) in changes)
            {
                var original = table.Rows[index];
                var edited = _overrides.For(original) is { } saved ? new Dictionary<string, string>(saved) : new Dictionary<string, string>();
                edited[_photoPlanColumn!] = value;
                _overrides.Set(table.Columns, original, edited);
            }
            if (absolute) AllowAbsolutePaths = true;
            PhotoSummary = $"{changes.Count:N0} photo(s) applied.";
            _photoPlan = null;
            LoadEdits();
            RefreshCardPreview();
            RefreshSheetPreview();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorMessage = "Not all photos were saved: " + ex.Message; }
    }

    private void ShowOutputs(IReadOnlyList<OutputEntry> outputs, string root)
    {
        CreatedFiles.Clear();
        foreach (var group in outputs.GroupBy(o => (o.Path, o.Type, o.Status)))
        {
            var first = group.First();
            var ids = group.SelectMany(o => o.RecordIds).Distinct().Select(i => i + 1).ToList();
            var records = ids.Count == 0 ? string.Empty : ids.Count > 6 ? $", {ids.Count:N0} records" : ", record " + string.Join(", ", ids);
            var pages = first.PageNumber > 0 ? $", {group.Count():N0} page(s)" : string.Empty;
            var sides = string.Join(" and ", group.Select(o => o.Side).Where(x => x.Length > 0).Distinct());
            var name = first.Path.Length == 0 ? "no file" : Path.GetRelativePath(root, first.Path);
            CreatedFiles.Add(new ResultRow($"{first.Status}: {first.Type}, {name}{pages}{records} {sides} {first.Error}", first.Path));
        }
    }

    /// <summary>After a restart, the Results step shows the most recent job from disk.</summary>
    private void ShowLastJob()
    {
        if (IsGenerating || CreatedFiles.Count > 0) return;
        if (JobRecovery.LoadAll(Path.Combine(_appRoot, "jobs")).FirstOrDefault() is not { } job) return;
        TotalRecords = job.Selected.Count;
        SuccessCount = job.CompletedCards;
        FailedCount = job.FailedCards;
        NotProcessedCount = job.UnprocessedCards;
        FileCount = job.Outputs.Count(o => o.Saved && o.Type is OutputType.Png or OutputType.Jpeg or OutputType.PdfCard);
        PageCount = job.Outputs.Count(o => o.Saved && o.Type == OutputType.SheetPdf);
        ResultText = $"Previous job: {job.Status}. Output folder: {job.OutputRoot}";
        ShowOutputs(job.Outputs, job.OutputRoot);
    }

    [RelayCommand]
    private void OpenSelectedFile() => Open(SelectedFile?.Path);
}

public sealed record ResultRow(string Text, string Path);
