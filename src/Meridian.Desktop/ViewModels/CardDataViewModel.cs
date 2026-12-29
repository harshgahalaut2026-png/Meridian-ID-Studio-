using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Core.Design;
using Meridian.Core.Licensing;
using Meridian.Core.Models;
using Meridian.Core.Pdf;
using Meridian.Core.Projects;
using Meridian.Core.Records;
using Meridian.Core.Rendering;
using Meridian.Desktop.Rendering;
using Meridian.Desktop.Services;

namespace Meridian.Desktop.ViewModels;

public sealed record SheetChoice(int Index, string Name)
{
    public override string ToString() => Name;
}

public sealed record SideChoice(string Label, ExportSides Value);

public sealed record FormatChoice(string Label, CardImageFormat Value);

/// <summary>One line of the record preview: a design field, the column it reads and the value this record has there.</summary>
public sealed record FieldRowItem(string Field, string Column, string Value, string State, string StateText, string? Message);

/// <summary>One design field with a drop-down of spreadsheet columns.</summary>
public sealed partial class MappingRowViewModel : ObservableObject
{
    private readonly Action<string, string?> _choose;
    private bool _updating;
    private string? _selectedColumn;

    public MappingRowViewModel(string field, Action<string, string?> choose)
    {
        Field = field;
        _choose = choose;
    }

    public string Field { get; }

    [ObservableProperty] private string _useText = string.Empty;
    [ObservableProperty] private IReadOnlyList<string> _columns = Array.Empty<string>();
    [ObservableProperty] private string _status = string.Empty;
    [ObservableProperty] private string _note = string.Empty;
    [ObservableProperty] private bool _isMissing;

    public string? SelectedColumn
    {
        get => _selectedColumn;
        set
        {
            if (_updating || value is null || string.Equals(value, _selectedColumn, StringComparison.Ordinal)) return;
            _selectedColumn = value;
            OnPropertyChanged();
            _choose(Field, value);
        }
    }

    public void Update(MappingEntry entry, IReadOnlyList<string> columns)
    {
        _updating = true;
        try
        {
            if (!Columns.SequenceEqual(columns)) Columns = columns;
            UseText = entry.Use switch { BoundFieldUse.Image => "image", BoundFieldUse.Barcode => "barcode / QR", _ => "text" };
            Status = entry.Status switch { MappingStatus.Mapped => "mapped", MappingStatus.AutoMatched => "auto", _ => "missing" };
            Note = entry.Note;
            IsMissing = entry.Status == MappingStatus.Missing;
            _selectedColumn = entry.Column;
            OnPropertyChanged(nameof(SelectedColumn));
        }
        finally { _updating = false; }
    }
}

/// <summary>
/// The "Card data" page: choose a spreadsheet, map its columns to the fields of the card design, preview real records and
/// generate cards as PNG files. It is a singleton so a running generation and the chosen options survive page changes.
/// </summary>
public sealed partial class CardDataViewModel : ViewModelBase
{
    public const string RecordNumberChoice = "(record number)";
    private const int MaxGridRows = 20_000;
    private const int PreviewDpi = 200;

    private readonly CardDataSession _data;
    private readonly ProjectSession _project;
    private readonly IDialogService _dialogs;
    private readonly WpfCardRenderer _renderer;
    private readonly INavigationService _navigation;
    private readonly IBarcodeService _barcodes;
    private readonly ISettingsService _settings;
    private readonly LicenseService _license;
    private readonly IPrintWindowService _printWindow;
    private CancellationTokenSource? _cts;
    private TabularData? _gridTable;
    private bool _suppressSheet;
    private bool _refreshing;
    private int _gridIndex;
    private string _recordNumberText = "1";

    public CardDataViewModel(
        CardDataSession data, ProjectSession project, IDialogService dialogs, WpfCardRenderer renderer, INavigationService navigation,
        IBarcodeService barcodes, ISettingsService settings, LicenseService license, IPrintWindowService printWindow)
    {
        _data = data; _project = project; _dialogs = dialogs; _renderer = renderer; _navigation = navigation;
        _barcodes = barcodes; _settings = settings; _license = license; _printWindow = printWindow;
        SelectedSides = SideChoices[0];
        SelectedFormat = FormatChoices[0];
        SelectedNameColumn = RecordNumberChoice;
        LoadOutputSettings(_project.Output, fromProject: false);
        _project.ProjectReplaced += (_, _) => LoadOutputSettings(_project.Output, fromProject: true);
        _data.Changed += (_, _) => OnDataChanged();
        _project.Editor.Changed += (_, _) => OnDesignChanged();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsBusy)) OnPropertyChanged(nameof(IsIdle));
        };
    }

    // ---------- source ----------
    public ObservableCollection<SheetChoice> Sheets { get; } = new();
    [ObservableProperty] private SheetChoice? _selectedSheet;
    [ObservableProperty] private string _sourceText = "No data file chosen.";
    [ObservableProperty] private string _dataSummary = string.Empty;
    [ObservableProperty] private string _imageFolderText = string.Empty;
    [ObservableProperty] private DataView? _recordsView;
    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private bool _hasSource;
    [ObservableProperty] private bool _hasMultipleSheets;
    public bool IsIdle => !IsBusy;

    // ---------- mapping ----------
    public ObservableCollection<MappingRowViewModel> MappingRows { get; } = new();
    [ObservableProperty] private string _mappingSummary = "The design does not use any data fields yet.";
    [ObservableProperty] private string _mappingWarnings = string.Empty;
    [ObservableProperty] private bool _hasMappingRows;
    [ObservableProperty] private bool _hasMappingWarnings;

    // ---------- preview ----------
    public ObservableCollection<FieldRowItem> FieldRows { get; } = new();
    [ObservableProperty] private BitmapSource? _previewImage;
    [ObservableProperty] private string _recordLabel = "No records";
    [ObservableProperty] private string _previewNote = string.Empty;
    [ObservableProperty] private bool _hasPreviewNote;
    [ObservableProperty] private bool _previewBack;

    public bool PreviewFront
    {
        get => !PreviewBack;
        set { if (value) PreviewBack = false; }
    }

    partial void OnPreviewBackChanged(bool value)
    {
        OnPropertyChanged(nameof(PreviewFront));
        RefreshPreview();
    }

    public int GridIndex
    {
        get => _gridIndex;
        set
        {
            if (value < 0 || _refreshing || value == _gridIndex) return;
            _gridIndex = value;
            _data.SelectRecord(value);
        }
    }

    public string RecordNumberText
    {
        get => _recordNumberText;
        set
        {
            _recordNumberText = value ?? string.Empty;
            OnPropertyChanged();
            if (int.TryParse(_recordNumberText.Trim(), out var number) && number >= 1 && number <= _data.RecordCount) _data.SelectRecord(number - 1);
            else if (_data.HasData) { ErrorMessage = $"Enter a record number between 1 and {_data.RecordCount:N0}."; OnPropertyChanged(); }
        }
    }

    // ---------- export / generation options ----------
    public IReadOnlyList<int> Dpis { get; } = new[] { 150, 300, 600 };
    [ObservableProperty] private int _selectedDpi = 300;

    public IReadOnlyList<SideChoice> SideChoices { get; } = new[]
    {
        new SideChoice("Front only", ExportSides.Front),
        new SideChoice("Back only", ExportSides.Back),
        new SideChoice("Front and back (back only if it has objects)", ExportSides.FrontAndBack),
    };
    [ObservableProperty] private SideChoice _selectedSides;

    public IReadOnlyList<FormatChoice> FormatChoices { get; } = new[]
    {
        new FormatChoice("PNG image", CardImageFormat.Png),
        new FormatChoice("JPEG image", CardImageFormat.Jpeg),
        new FormatChoice("SVG vector drawing", CardImageFormat.Svg),
        new FormatChoice("PDF (exact card size)", CardImageFormat.Pdf),
    };
    [ObservableProperty] private FormatChoice _selectedFormat = null!;
    [ObservableProperty] private string _jpegQualityText = "92";
    [ObservableProperty] private bool _transparentBackground;
    [ObservableProperty] private bool _combinePdf = true;

    public ObservableCollection<string> NameColumns { get; } = new() { RecordNumberChoice };
    [ObservableProperty] private string _selectedNameColumn;

    [ObservableProperty] private string _outputFolder = string.Empty;
    [ObservableProperty] private bool _rangeOnly;
    [ObservableProperty] private string _rangeFrom = string.Empty;
    [ObservableProperty] private string _rangeTo = string.Empty;
    [ObservableProperty] private bool _skipProblemRecords = true;
    [ObservableProperty] private bool _overwriteFiles;
    [ObservableProperty] private bool _resumeRun;

    public bool AllRecords
    {
        get => !RangeOnly;
        set { if (value) RangeOnly = false; }
    }

    partial void OnRangeOnlyChanged(bool value) => OnPropertyChanged(nameof(AllRecords));

    // ---------- generation state ----------
    public ObservableCollection<string> FailureLines { get; } = new();
    [ObservableProperty] private bool _isGenerating;
    [ObservableProperty] private double _progressMax = 1;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private string _resultSummary = string.Empty;
    [ObservableProperty] private bool _hasResult;

    private bool _initializing;

    public override Task InitializeAsync()
    {
        _initializing = true;
        try { OnDataChanged(); }
        finally { _initializing = false; }
        return Task.CompletedTask;
    }

    // ---------- reacting to data / design changes ----------
    // The page is a singleton that lives on while other pages are shown; it only refreshes while it is the visible page
    // (InitializeAsync refreshes everything when the user comes back), so editing in the designer stays smooth.
    private bool IsCurrentPage => ReferenceEquals(_navigation.Current, this);

    private bool HasSourceFile => !string.IsNullOrWhiteSpace(_data.SourcePath);

    private void OnDesignChanged()
    {
        if (!IsCurrentPage) return;
        RefreshMapping();
        RefreshPreview();
    }

    private void OnDataChanged()
    {
        if (!IsCurrentPage && !_initializing) return;
        _refreshing = true;
        try
        {
            HasSource = !string.IsNullOrWhiteSpace(_data.SourcePath);
            HasData = _data.HasData;
            SourceText = _data.SourcePath is null ? "No data file chosen." : _data.SourcePath;
            if (_data.LoadProblem is not null) ErrorMessage = _data.LoadProblem;

            RefreshSheets();
            RefreshGrid();
            RefreshNameColumns();
            ImageFolderText = _data.EffectiveImageFolder is { } folder
                ? (string.IsNullOrWhiteSpace(_data.ImageFolder) ? folder + "  (spreadsheet's folder)" : folder)
                : "Choose a folder if cards use images from the spreadsheet.";
            DataSummary = _data.Table is null
                ? string.Empty
                : $"{_data.RecordCount:N0} record(s), {_data.Columns.Count} column(s): {string.Join(", ", _data.Columns.Take(12))}{(_data.Columns.Count > 12 ? ", ..." : "")}";
        }
        finally { _refreshing = false; }

        _gridIndex = _data.CurrentIndex;
        OnPropertyChanged(nameof(GridIndex));
        RefreshMapping();
        RefreshPreview();
    }

    private void RefreshSheets()
    {
        _suppressSheet = true;
        try
        {
            Sheets.Clear();
            foreach (var s in _data.Sheets) Sheets.Add(new SheetChoice(s.Index, s.Name));
            SelectedSheet = Sheets.FirstOrDefault(s => s.Index == _data.SheetIndex);
            HasMultipleSheets = Sheets.Count > 1;
        }
        finally { _suppressSheet = false; }
    }

    partial void OnSelectedSheetChanged(SheetChoice? value)
    {
        if (_suppressSheet || value is null || value.Index == _data.SheetIndex) return;
        _ = RunSafeAsync(() => _data.SelectSheetAsync(value.Index), "Reading sheet...");
    }

    private void RefreshGrid()
    {
        var table = _data.Table;
        if (ReferenceEquals(table, _gridTable)) return;
        _gridTable = table;
        if (table is null) { RecordsView = null; return; }

        var dt = new DataTable();
        dt.Columns.Add("n", typeof(int)).Caption = "No.";
        for (var i = 0; i < table.Columns.Count; i++) dt.Columns.Add($"c{i}", typeof(string)).Caption = table.Columns[i];
        var shown = Math.Min(table.Rows.Count, MaxGridRows);
        for (var r = 0; r < shown; r++)
        {
            var row = table.Rows[r];
            var values = new object[table.Columns.Count + 1];
            values[0] = r + 1;
            for (var c = 0; c < table.Columns.Count; c++) values[c + 1] = c < row.Length ? row[c] : string.Empty;
            dt.Rows.Add(values);
        }
        RecordsView = dt.DefaultView;
    }

    private void RefreshNameColumns()
    {
        var wanted = new[] { RecordNumberChoice }.Concat(_data.Columns).ToList();
        if (NameColumns.SequenceEqual(wanted)) return;
        var keep = SelectedNameColumn;
        NameColumns.Clear();
        foreach (var n in wanted) NameColumns.Add(n);
        SelectedNameColumn = NameColumns.Contains(keep) ? keep : RecordNumberChoice;
    }

    private void RefreshMapping()
    {
        var plan = _data.GetPlan();
        HasMappingRows = plan.HasFields;

        var sameFields = MappingRows.Count == plan.Entries.Count
                         && MappingRows.Zip(plan.Entries, (row, entry) => string.Equals(row.Field, entry.Field, StringComparison.Ordinal)).All(x => x);
        if (!sameFields)
        {
            MappingRows.Clear();
            foreach (var entry in plan.Entries) MappingRows.Add(new MappingRowViewModel(entry.Field, OnColumnChosen));
        }
        for (var i = 0; i < plan.Entries.Count; i++) MappingRows[i].Update(plan.Entries[i], _data.Columns);

        if (!plan.HasFields)
            MappingSummary = "The design does not use any data fields yet. In the designer, type {{FieldName}} into a text object or bind an object to a field.";
        else if (!_data.HasData)
            MappingSummary = $"{plan.Entries.Count} field(s) used by the design. Open a data file to map them.";
        else if (plan.IsComplete)
            MappingSummary = $"All {plan.Entries.Count} field(s) are mapped.";
        else
            MappingSummary = $"{plan.MissingFields.Count} of {plan.Entries.Count} field(s) have no column: {string.Join(", ", plan.MissingFields)}.";

        MappingWarnings = string.Join(Environment.NewLine, plan.Warnings);
        HasMappingWarnings = plan.Warnings.Count > 0;
    }

    private void OnColumnChosen(string field, string? column) => _data.SetColumn(field, column);

    private void RefreshPreview()
    {
        var preview = _data.GetPreview();
        FieldRows.Clear();
        foreach (var f in preview.Fields)
        {
            var value = f.Value.Length > 120 ? f.Value[..120] + "..." : f.Value;
            var text = f.State switch
            {
                FieldValueState.Missing => "no column",
                FieldValueState.Invalid => "invalid",
                FieldValueState.Empty => "empty",
                _ => string.Empty
            };
            FieldRows.Add(new FieldRowItem(f.Field, f.Column ?? "(none)", value, f.State.ToString(), text, f.Message));
        }

        CardDesign? design;
        string? note = null;
        if (preview.HasRecord)
        {
            design = preview.Card!.Design;
            RecordLabel = $"Record {preview.Number:N0} of {preview.Total:N0}";
            if (_recordNumberText != preview.Number.ToString()) { _recordNumberText = preview.Number.ToString(); OnPropertyChanged(nameof(RecordNumberText)); }
            if (preview.Issues.Count > 0)
                note = string.Join(Environment.NewLine, preview.Issues.Select(i => i.Message));
            else if (preview.Fields.Any(f => f.State == FieldValueState.Empty))
                note = "Some fields are empty for this record: " + string.Join(", ", preview.Fields.Where(f => f.State == FieldValueState.Empty).Select(f => f.Field)) + ".";
        }
        else
        {
            design = _project.Editor.Design;
            RecordLabel = _data.HasData ? "The data has no records" : "No records";
            note = _data.HasData
                ? "The file has a header row but no records."
                : "No data loaded: the design is shown as drawn.";
        }

        PreviewNote = note ?? string.Empty;
        HasPreviewNote = note is not null;

        try
        {
            PreviewImage = _renderer.RenderBitmap(design, PreviewBack ? CardSide.Back : CardSide.Front, PreviewDpi, strict: false);
        }
        catch (CardRenderException ex)
        {
            PreviewImage = null;
            PreviewNote = ex.Message;
            HasPreviewNote = true;
        }
    }

    // ---------- commands: source ----------
    [RelayCommand]
    private Task ChooseFileAsync()
    {
        var path = _dialogs.PickOpenFile("Spreadsheets (*.xlsx;*.xls;*.csv)|*.xlsx;*.xls;*.csv|All files (*.*)|*.*");
        if (path is null) return Task.CompletedTask;
        return RunSafeAsync(async () =>
        {
            await _data.LoadFileAsync(path);
            StatusMessage = $"Loaded {_data.RecordCount:N0} record(s) from {Path.GetFileName(path)}.";
        }, "Reading file...");
    }

    [RelayCommand]
    private Task RefreshAsync()
    {
        if (!HasSourceFile) { ErrorMessage = "Choose a data file first."; return Task.CompletedTask; }
        return RunSafeAsync(async () =>
        {
            await _data.RefreshAsync();
            StatusMessage = $"Reloaded: {_data.RecordCount:N0} record(s).";
        }, "Reading file...");
    }

    [RelayCommand]
    private void RemoveSource()
    {
        if (!HasSourceFile) return;
        if (!_dialogs.Confirm("Remove data", "Detach the data file and its field mapping from this project? The file itself is not deleted.")) return;
        ErrorMessage = null;
        _data.Clear();
        StatusMessage = "Data file removed from the project.";
    }

    [RelayCommand]
    private void ChooseImageFolder()
    {
        var folder = _dialogs.PickFolder("Folder that contains the images named in the spreadsheet");
        if (folder is not null) _data.SetImageFolder(folder);
    }

    [RelayCommand]
    private void UseSpreadsheetFolderForImages() => _data.SetImageFolder(null);

    [RelayCommand]
    private void AutoMatchFields()
    {
        _data.ResetMapping();
        StatusMessage = "Manual choices cleared; fields are matched by name.";
    }

    // ---------- commands: navigation ----------
    [RelayCommand] private void PreviousRecord() => _data.Previous();
    [RelayCommand] private void NextRecord() => _data.Next();
    [RelayCommand] private void FirstRecord() => _data.SelectRecord(0);
    [RelayCommand] private void LastRecord() => _data.SelectRecord(_data.RecordCount - 1);

    // ---------- output settings (stored in the project and as application defaults) ----------
    private int JpegQuality => int.TryParse(JpegQualityText.Trim(), out var q) ? q : -1;

    private void LoadOutputSettings(OutputSettings? fromProjectSettings, bool fromProject)
    {
        var app = _settings.Current;
        var o = fromProjectSettings;
        var format = o?.Format ?? app.ExportFormat;
        SelectedFormat = FormatChoices.First(f => f.Value == format);
        SelectedDpi = Dpis.Contains(o?.Dpi ?? app.ExportDpi) ? (o?.Dpi ?? app.ExportDpi) : 300;
        JpegQualityText = (o?.JpegQuality ?? app.JpegQuality).ToString();
        TransparentBackground = o?.TransparentBackground ?? false;
        CombinePdf = o?.CombinePdf ?? true;
        SelectedSides = SideChoices.First(c => c.Value == (o?.Sides ?? ExportSides.Front));
        var folder = o?.OutputFolder ?? app.LastOutputFolder;
        if (!string.IsNullOrWhiteSpace(folder)) OutputFolder = folder;
        else if (fromProject) OutputFolder = string.Empty;
    }

    /// <summary>Stores the current choices in the project (saved with it) and as defaults for new projects.</summary>
    private void PersistOutputSettings()
    {
        var nameColumn = SelectedNameColumn == RecordNumberChoice ? null : SelectedNameColumn;
        var current = _project.Output ?? new OutputSettings();
        _project.SetOutput(current with
        {
            Format = SelectedFormat.Value, Dpi = SelectedDpi, Sides = SelectedSides.Value, JpegQuality = Math.Clamp(JpegQuality, 1, 100),
            TransparentBackground = TransparentBackground, CombinePdf = CombinePdf,
            OutputFolder = string.IsNullOrWhiteSpace(OutputFolder) ? null : OutputFolder, NameColumn = nameColumn
        });
        try
        {
            _settings.Save(_settings.Current with
            {
                ExportFormat = SelectedFormat.Value, ExportDpi = SelectedDpi, JpegQuality = Math.Clamp(JpegQuality, 1, 100),
                LastOutputFolder = string.IsNullOrWhiteSpace(OutputFolder) ? _settings.Current.LastOutputFolder : OutputFolder
            });
        }
        catch (IOException ex) { Serilog.Log.Warning(ex, "Could not save export defaults"); }
    }

    private CardOutputOptions BuildOutputOptions(string folder) => new(
        folder, SelectedFormat.Value, SelectedDpi, SelectedSides.Value, OverwriteFiles, JpegQuality, TransparentBackground, CombinePdf,
        CombinedPdfName: OutputNamer.Sanitize(_project.Name, "cards"));

    [RelayCommand]
    private void OpenPrint()
    {
        PersistOutputSettings();
        _printWindow.Show();
    }

    // ---------- commands: export ----------
    [RelayCommand]
    private Task ExportCurrentAsync()
    {
        var preview = _data.GetPreview();
        if (!preview.HasRecord)
        {
            ErrorMessage = "There is no record to export. Open a data file first.";
            return Task.CompletedTask;
        }
        if (!_license.CanUseFullFeatures) { ErrorMessage = "The trial has ended. Activate a license in About to export."; return Task.CompletedTask; }

        var format = SelectedFormat.Value;
        var options = BuildOutputOptions(".");
        var optionsProblem = options.Validate();
        if (optionsProblem is not null) { ErrorMessage = optionsProblem; return Task.CompletedTask; }

        var side = PreviewBack ? CardSide.Back : CardSide.Front;
        var stem = OutputNamer.Sanitize(_data.ValueAt(preview.Index, SelectedNameColumn == RecordNumberChoice ? null : SelectedNameColumn),
            $"card_{preview.Number:D4}");
        var ext = CardImageFormats.Extension(format);
        var filter = $"{CardImageFormats.Label(format)} (*{ext})|*{ext}";
        var path = _dialogs.PickSaveFile(filter, $"{stem}_{(side == CardSide.Front ? "front" : "back")}{ext}");
        if (path is null) return Task.CompletedTask;
        var design = preview.Card!.Design;
        var dpi = SelectedDpi;
        PersistOutputSettings();

        return RunSafeAsync(async () =>
        {
            var bytes = await RenderSingleAsync(design, side, format, dpi);
            var temp = path + ".part";
            try
            {
                await File.WriteAllBytesAsync(temp, bytes);
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                try { File.Delete(temp); } catch (IOException) { }
                throw;
            }
            StatusMessage = $"Saved {Path.GetFileName(path)} ({CardImageFormats.Label(format)}, {dpi} dpi).";
        }, "Rendering...");
    }

    private async Task<byte[]> RenderSingleAsync(CardDesign design, CardSide side, CardImageFormat format, int dpi)
    {
        switch (format)
        {
            case CardImageFormat.Png:
                return TransparentBackground
                    ? await _renderer.RenderTransparentPngAsync(design, side, dpi, strict: true)
                    : await _renderer.RenderPngAsync(design, side, dpi, strict: true);
            case CardImageFormat.Jpeg:
                return await _renderer.RenderJpegAsync(design, side, dpi, strict: true, JpegQuality);
            case CardImageFormat.Svg:
            {
                CardRenderMath.Validate(design.Size, dpi);
                var svg = SvgCardWriter.Write(design, side, _barcodes, strict: true, TransparentBackground);
                if (svg.Warnings.Count > 0) StatusMessage = "SVG note: " + string.Join(" ", svg.Warnings);
                return new System.Text.UTF8Encoding(false).GetBytes(svg.Svg);
            }
            default:
            {
                var raw = await _renderer.RenderRawAsync(design, side, dpi, strict: true);
                using var ms = new MemoryStream();
                using (var pdf = new PdfStreamWriter(ms, "Meridian card", leaveOpen: true))
                {
                    pdf.AddBgraPage(design.Size.WidthMm, design.Size.HeightMm, raw.Width, raw.Height, raw.Bgra32);
                    pdf.Finish();
                }
                return ms.ToArray();
            }
        }
    }

    /// <summary>Quality check: reports problems in every selected record without writing any file.</summary>
    [RelayCommand]
    private Task CheckRecordsAsync()
    {
        if (!_data.HasData || _data.RecordCount == 0) { ErrorMessage = "Open a data file with records first."; return Task.CompletedTask; }

        IReadOnlyList<int> indices;
        try
        {
            indices = RecordSelection.Range(_data.RecordCount, RangeOnly ? ParseNumber(RangeFrom) : null, RangeOnly ? ParseNumber(RangeTo) : null);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            ErrorMessage = ex.Message;
            return Task.CompletedTask;
        }

        var request = _data.CreateBulkRequest(indices, skipRecordsWithErrors: false);
        var nameColumn = SelectedNameColumn == RecordNumberChoice ? null : SelectedNameColumn;
        return RunSafeAsync(async () =>
        {
            var report = await Task.Run(() => DataCheck.Run(
                request.Design, request.Mapping, request.Table, indices, request.ImageBaseDirectory, nameColumn));

            FailureLines.Clear();
            if (report.UnmappedFields.Count > 0) FailureLines.Add($"Fields with no column: {string.Join(", ", report.UnmappedFields)}");
            foreach (var issue in report.Issues.Take(200)) FailureLines.Add($"Record {issue.RecordIndex + 1:N0}: {issue.Message}");
            if (report.Issues.Count > 200) FailureLines.Add($"... and {report.Issues.Count - 200:N0} more problems.");

            // duplicates are looked for in the whole table; only report those that touch the selected records
            var selected = indices.ToHashSet();
            var duplicates = report.Duplicates.Where(d => d.RecordIndices.Count(selected.Contains) > 1).ToList();
            foreach (var d in duplicates.Take(50))
                FailureLines.Add($"Same file name '{d.Value}' for records {string.Join(", ", d.RecordIndices.Where(selected.Contains).Take(10).Select(i => i + 1))} (a number will be added, or the file overwritten in a later run).");

            var bad = report.RecordsWithIssues.Count;
            ResultSummary = report.IsClean && duplicates.Count == 0
                ? $"Checked {report.RecordsChecked:N0} record(s): no problems found."
                : $"Checked {report.RecordsChecked:N0} record(s): {bad:N0} with problems, {duplicates.Count:N0} repeated file name(s).";
            HasResult = true;
            StatusMessage = "Check finished. No files were written.";
        }, "Checking records...");
    }

    [RelayCommand]
    private void ChooseOutputFolder()
    {
        var folder = _dialogs.PickFolder("Folder for the generated cards");
        if (folder is not null) OutputFolder = folder;
    }

    [RelayCommand]
    private void CancelGeneration() => _cts?.Cancel();

    [RelayCommand]
    private Task GenerateAsync()
    {
        if (!_data.HasData) { ErrorMessage = "Open a data file first."; return Task.CompletedTask; }
        if (_data.RecordCount == 0) { ErrorMessage = "The data file has no records."; return Task.CompletedTask; }
        if (string.IsNullOrWhiteSpace(OutputFolder)) { ErrorMessage = "Choose an output folder first."; return Task.CompletedTask; }

        IReadOnlyList<int> indices;
        try
        {
            indices = RecordSelection.Range(_data.RecordCount, RangeOnly ? ParseNumber(RangeFrom) : null, RangeOnly ? ParseNumber(RangeTo) : null);
        }
        catch (ArgumentException ex)
        {
            ErrorMessage = ex.Message;
            return Task.CompletedTask;
        }
        catch (FormatException ex)
        {
            ErrorMessage = ex.Message;
            return Task.CompletedTask;
        }

        var plan = _data.GetPlan();
        if (!plan.IsComplete)
        {
            ErrorMessage = $"These fields have no column yet: {string.Join(", ", plan.MissingFields)}. Map them before generating.";
            return Task.CompletedTask;
        }
        try { CardRenderMath.Validate(_project.Editor.Design.Size, SelectedDpi); }
        catch (CardRenderException ex) { ErrorMessage = ex.Message; return Task.CompletedTask; }
        var optionsProblem = BuildOutputOptions(OutputFolder).Validate();
        if (optionsProblem is not null) { ErrorMessage = optionsProblem; return Task.CompletedTask; }
        if (!_license.CanUseFullFeatures) { ErrorMessage = "The trial has ended. Activate a license in About to generate cards."; return Task.CompletedTask; }
        PersistOutputSettings();

        return RunSafeAsync(() => RunGenerationAsync(indices), "Generating cards...");
    }

    private static int? ParseNumber(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (int.TryParse(text.Trim(), out var n)) return n;
        throw new FormatException($"'{text.Trim()}' is not a record number.");
    }

    private async Task RunGenerationAsync(IReadOnlyList<int> indices)
    {
        var folder = OutputFolder;
        var nameColumn = SelectedNameColumn == RecordNumberChoice ? null : SelectedNameColumn;
        var request = _data.CreateBulkRequest(indices, SkipProblemRecords);
        using var sink = new ExportCardSink(_renderer, BuildOutputOptions(folder), i => _data.ValueAt(i, nameColumn), _barcodes);
        var journal = ResumeRun ? Path.Combine(folder, ".meridian-bulk.journal") : null;

        FailureLines.Clear();
        HasResult = false;
        ResultSummary = string.Empty;
        ProgressMax = Math.Max(1, indices.Count);
        ProgressValue = 0;
        ProgressText = $"0 of {indices.Count:N0}";
        IsGenerating = true;
        _cts = new CancellationTokenSource();
        try
        {
            Directory.CreateDirectory(folder);
            var progress = new Progress<BulkProgress>(p =>
            {
                ProgressValue = p.Done;
                ProgressText = $"{p.Done:N0} of {p.Total:N0} (record {p.CurrentRecord + 1:N0}{(p.Failed > 0 ? $", {p.Failed:N0} failed" : string.Empty)})";
            });
            BulkReport? report = null;
            try { report = await new BulkGenerator().RunAsync(request, sink, journal, progress, _cts.Token); }
            finally { await sink.CompleteAsync(incomplete: report is null || report.Cancelled); }   // closes a combined PDF, also after a cancellation
            var notes = sink.Warnings.ToList();
            if (ResumeRun && !sink.SupportsResume) notes.Add("A single combined PDF cannot continue an earlier run, so all selected cards were generated again.");
            ShowReport(report, request, sink.WrittenFiles.Count, notes);
        }
        finally
        {
            IsGenerating = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private void ShowReport(BulkReport report, BulkRequest request, int filesWritten, IReadOnlyList<string> notes)
    {
        var lines = new List<string>();
        foreach (var f in report.Failed.Take(200)) lines.Add($"Record {f.RecordIndex + 1:N0}: failed - {f.Reason}");
        if (report.Failed.Count > 200) lines.Add($"... and {report.Failed.Count - 200:N0} more failures.");

        foreach (var index in report.Skipped.Take(200))
        {
            string reason;
            try
            {
                var bound = RecordBinder.Bind(request.Design, request.Mapping, RecordBinder.GetRecord(request.Table, index), request.ImageBaseDirectory);
                reason = bound.Issues.Count > 0 ? bound.Issues[0].Message : "has problems";
            }
            catch (Exception ex) when (ex is ArgumentException) { reason = ex.Message; }
            lines.Add($"Record {index + 1:N0}: skipped - {reason}");
        }
        if (report.Skipped.Count > 200) lines.Add($"... and {report.Skipped.Count - 200:N0} more skipped records.");
        foreach (var note in notes) lines.Add("Note: " + note);
        foreach (var l in lines) FailureLines.Add(l);

        var parts = new List<string> { $"{report.Succeeded:N0} of {report.Total:N0} card(s) done" };
        if (report.Resumed > 0) parts.Add($"{report.Resumed:N0} were already done in an earlier run");
        if (report.Failed.Count > 0) parts.Add($"{report.Failed.Count:N0} failed");
        if (report.Skipped.Count > 0) parts.Add($"{report.Skipped.Count:N0} skipped because of problems");
        ResultSummary = (report.Cancelled ? "Cancelled. " : "Finished. ") + string.Join("; ", parts) + $". {filesWritten:N0} file(s) written to {OutputFolder}.";
        HasResult = true;
        StatusMessage = report.Cancelled ? "Generation cancelled." : "Generation finished.";
    }
}
