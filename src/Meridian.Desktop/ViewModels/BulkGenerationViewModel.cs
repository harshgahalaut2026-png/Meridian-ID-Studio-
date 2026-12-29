using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Batch;
using Meridian.Core.Configuration;
using Meridian.Core.Design;
using Meridian.Core.Licensing;
using Meridian.Core.Printing;
using Meridian.Core.Projects;
using Meridian.Core.Records;
using Meridian.Core.Rendering;
using Meridian.Desktop.Helpers;
using Meridian.Desktop.Rendering;
using Meridian.Desktop.Services;
using Serilog;

namespace Meridian.Desktop.ViewModels;

public sealed partial class BatchRecordRow : ObservableObject
{
    public BatchRecordRow(int index, string label) { Index = index; Label = label; }
    public int Index { get; }
    public string Label { get; }
    [ObservableProperty] private bool _isSelected = true;
    [ObservableProperty] private string _state = string.Empty;
}

public sealed partial class OverrideRow : ObservableObject
{
    public OverrideRow(string column, string value) { Column = column; _value = value; }
    public string Column { get; }
    [ObservableProperty] private string _value;
}

public sealed partial class BatchMappingRow : ObservableObject
{
    private readonly Action<string, string?> _changed;
    public BatchMappingRow(string field, string? column, IReadOnlyList<string> columns, Action<string, string?> changed)
    {
        Field = field; Columns = columns; _column = column; _changed = changed;
    }
    public string Field { get; }
    public IReadOnlyList<string> Columns { get; }
    [ObservableProperty] private string? _column;
    partial void OnColumnChanged(string? value) => _changed(Field, value);
    [ObservableProperty] private string _sample = "";
}

/// <summary>Guided bulk generation: design and data, records, output settings, then validate, confirm and generate.</summary>
public sealed partial class BulkGenerationViewModel : ViewModelBase
{
    private readonly ProjectSession _project;
    private readonly CardDataSession _data;
    private readonly WpfCardRenderer _renderer;
    private readonly SheetRenderer _sheets;
    private readonly IBarcodeService _barcodes;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly LicenseService _license;
    private readonly string _memoryFile;
    private readonly string _importFolder;
    private CancellationTokenSource? _cts;
    private Meridian.Core.Models.TabularData? _rowsFor;
    private bool _updating;
    private readonly string _appRoot;
    private readonly MappingProfiles _profiles;
    private RecordOverrides _overrides = new();

    public BulkGenerationViewModel(ProjectSession project, CardDataSession data, WpfCardRenderer renderer, SheetRenderer sheets,
        IDialogService dialogs, INavigationService navigation, LicenseService license, AppPaths paths, IBarcodeService barcodes)
    {
        _project = project; _data = data; _renderer = renderer; _sheets = sheets; _dialogs = dialogs; _navigation = navigation; _license = license; _barcodes = barcodes;
        _memoryFile = Path.Combine(paths.Root, "bulk-output-folder.txt");
        _importFolder = Path.Combine(paths.Root, "imports");
        _appRoot = paths.Root;
        _profiles = new MappingProfiles(Path.Combine(paths.Root, "mapping-profiles.json"));
        foreach (var name in _profiles.Names) ProfileNames.Add(name);
        try { if (File.Exists(_memoryFile)) _outputFolder = File.ReadAllText(_memoryFile).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warning(ex, "Could not read the last output folder"); }
        _data.Changed += (_, _) => Reload();
        _project.Editor.Changed += (_, _) => Reload();
    }

    public override Task InitializeAsync() { Reload(); ShowLastJob(); return Task.CompletedTask; }

    public ObservableCollection<BatchRecordRow> Records { get; } = new();
    public ObservableCollection<BatchMappingRow> Mappings { get; } = new();
    public ObservableCollection<SheetInfo> Worksheets { get; } = new();
    public ObservableCollection<string> Messages { get; } = new();
    public ObservableCollection<string> Columns { get; } = new();

    public ObservableCollection<OverrideRow> Edits { get; } = new();
    public ObservableCollection<string> ProfileNames { get; } = new();
    [ObservableProperty] private string _profileName = string.Empty;
    [ObservableProperty] private string? _selectedProfile;
    [ObservableProperty] private string _filterText = string.Empty;
    [ObservableProperty] private BatchRecordRow? _selectedRow;
    [ObservableProperty] private OverrideRow? _selectedEdit;

    partial void OnSelectedRowChanged(BatchRecordRow? value) { if (value is not null) PreviewRecord = value.Index; }

    partial void OnFilterTextChanged(string value)
    {
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(Records);
        view.Filter = item => item is BatchRecordRow row && row.Label.Contains(value.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<int> Layouts => SheetPresets.CardsPerPage;
    public IReadOnlyList<int> Dpis { get; } = new[] { 150, 300, 600 };
    public IReadOnlyList<string> SideChoices { get; } = new[] { "Front only", "Back only", "Front and back" };
    public IReadOnlyList<string> Orientations { get; } = new[] { "Automatic", "Portrait", "Landscape" };

    [ObservableProperty] private string _dataText = string.Empty;
    [ObservableProperty] private SheetInfo? _selectedWorksheet;
    [ObservableProperty] private string _photoFolderText = string.Empty;
    [ObservableProperty] private bool _allowAbsolutePaths;
    [ObservableProperty] private string _pdfPageText = "1";

    [ObservableProperty] private bool _png = true;
    [ObservableProperty] private bool _jpeg;
    [ObservableProperty] private bool _pdfPerCard;
    [ObservableProperty] private bool _combinedPdf;
    [ObservableProperty] private bool _printSheet = true;
    [ObservableProperty] private bool _separateSheetSides;
    [ObservableProperty] private string _sides = "Front only";
    [ObservableProperty] private int _dpi = 300;
    [ObservableProperty] private string? _nameColumn1;
    [ObservableProperty] private string? _nameColumn2;

    [ObservableProperty] private int _cardsPerPage = 8;
    [ObservableProperty] private bool _customGrid;
    [ObservableProperty] private string _columnsText = "2";
    [ObservableProperty] private string _rowsText = "4";
    [ObservableProperty] private string _orientation = "Automatic";
    [ObservableProperty] private bool _customPaper;
    [ObservableProperty] private string _paperWidthText = "210";
    [ObservableProperty] private string _paperHeightText = "297";
    [ObservableProperty] private string _marginText = "10";
    [ObservableProperty] private string _spacingText = "2";
    [ObservableProperty] private bool _cropMarks = true;

    [ObservableProperty] private string _outputFolder = string.Empty;
    [ObservableProperty] private string _individualFolderName = "Individual Cards";
    [ObservableProperty] private string _sheetFolderName = "Print Sheets";
    [ObservableProperty] private string _pdfFolderName = "PDF Exports";
    [ObservableProperty] private string _reportFolderName = "Generation Report";

    [ObservableProperty] private int _previewRecord;
    [ObservableProperty] private string _previewLabel = string.Empty;
    [ObservableProperty] private string _previewIssues = string.Empty;
    [ObservableProperty] private BitmapSource? _frontPreview;
    [ObservableProperty] private BitmapSource? _backPreview;
    [ObservableProperty] private BitmapSource? _sheetPreview;
    [ObservableProperty] private string _sheetSummary = string.Empty;
    [ObservableProperty] private int _sheetPage;
    [ObservableProperty] private double _zoom = 1;

    [ObservableProperty] private bool _isGenerating;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private double _progressMax = 1;
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private string _resultText = string.Empty;
    [ObservableProperty] private string? _lastReport;
    [ObservableProperty] private string? _lastSheet;

    public bool IsIdle => !IsGenerating;
    partial void OnIsGeneratingChanged(bool value) => OnPropertyChanged(nameof(IsIdle));

    partial void OnSelectedWorksheetChanged(SheetInfo? value)
    {
        if (!_updating && value is not null && value.Index != _data.SheetIndex)
            _ = RunSafeAsync(() => _data.SelectSheetAsync(value.Index));
    }
    partial void OnPreviewRecordChanged(int value)
    {
        SelectedRow = value >= 0 && value < Records.Count ? Records[value] : SelectedRow;
        LoadEdits();
        RefreshCardPreview();
    }
    partial void OnSheetPageChanged(int value) => RefreshSheetPreview();
    partial void OnAllowAbsolutePathsChanged(bool value) => RefreshCardPreview();
    partial void OnSidesChanged(string value) => RefreshSheetPreview();
    partial void OnPrintSheetChanged(bool value) => RefreshSheetPreview();
    partial void OnCardsPerPageChanged(int value) => RefreshSheetPreview();
    partial void OnCustomGridChanged(bool value) => RefreshSheetPreview();
    partial void OnColumnsTextChanged(string value) => RefreshSheetPreview();
    partial void OnRowsTextChanged(string value) => RefreshSheetPreview();
    partial void OnOrientationChanged(string value) => RefreshSheetPreview();
    partial void OnCustomPaperChanged(bool value) => RefreshSheetPreview();
    partial void OnPaperWidthTextChanged(string value) => RefreshSheetPreview();
    partial void OnPaperHeightTextChanged(string value) => RefreshSheetPreview();
    partial void OnMarginTextChanged(string value) => RefreshSheetPreview();
    partial void OnSpacingTextChanged(string value) => RefreshSheetPreview();
    partial void OnCropMarksChanged(bool value) => RefreshSheetPreview();

    // ---------- design and data ----------
    private void Reload()
    {
        if (_updating || IsGenerating || !ReferenceEquals(_navigation.Current, this)) return;   // no rendering while another page is open
        _updating = true;
        try
        {
            DataText = _data.HasData ? $"{Path.GetFileName(_data.SourcePath)}: {_data.RecordCount:N0} records" : _data.LoadProblem ?? "No spreadsheet loaded.";
            PhotoFolderText = _data.EffectiveImageFolder ?? "(none)";
            Worksheets.Clear();
            foreach (var s in _data.Sheets) Worksheets.Add(s);
            SelectedWorksheet = Worksheets.FirstOrDefault(s => s.Index == _data.SheetIndex);

            if (!ReferenceEquals(_rowsFor, _data.Table))
            {
                _rowsFor = _data.Table;
                Records.Clear();
                Columns.Clear();
                _overrides = _data.SourcePath is { } source
                    ? new RecordOverrides(Path.Combine(_appRoot, "bulk-corrections", RecordOverrides.Fingerprint(new[] { source.ToUpperInvariant() }) + ".json"))
                    : new RecordOverrides();
                foreach (var c in _data.Columns) Columns.Add(c);
                var rows = _data.Table?.Rows;
                for (var i = 0; rows is not null && i < rows.Count; i++)
                    Records.Add(new BatchRecordRow(i, $"{i + 1}. {string.Join(" | ", rows[i].Take(4))}"));
                NameColumn1 = Columns.FirstOrDefault(c => c.Contains("roll", StringComparison.OrdinalIgnoreCase));
                NameColumn2 = Columns.FirstOrDefault(c => c.Contains("name", StringComparison.OrdinalIgnoreCase));
                IdentifierColumn = NameColumn1 ?? Columns.FirstOrDefault();
                PhotoColumn = Columns.FirstOrDefault(c => c.Contains("photo", StringComparison.OrdinalIgnoreCase));
                _photoPlan = null;
                PhotoRows.Clear();
                PreviewRecord = 0;
                LoadEdits();
                SelectedRow = Records.FirstOrDefault();
            }

            Mappings.Clear();
            if (_data.HasData)
                foreach (var entry in _data.GetPlan().Entries)
                    Mappings.Add(new BatchMappingRow(entry.Field, entry.Column, _data.Columns, (f, c) => _data.SetColumn(f, c)));
        }
        finally { _updating = false; }
        OnPropertyChanged(nameof(MappingHint));
        RefreshMappingSamples();
        RefreshCardPreview();
        RefreshSheetPreview();
    }

    public string MappingHint =>
        !_data.HasData ? "Import a spreadsheet first. Its columns will appear here."
        : Mappings.Count == 0 ? $"{Columns.Count} columns found ({string.Join(", ", Columns)}), but this card design has no data fields yet. Click a column above to put it on the card."
        : $"{Mappings.Count(x => x.Column is not null)} of {Mappings.Count} card fields are mapped. The value under each one is from the previewed record.";

    private void RefreshMappingSamples()
    {
        var rows = _data.Table?.Rows;
        var row = rows is not null && PreviewRecord >= 0 && PreviewRecord < rows.Count ? rows[PreviewRecord] : null;
        foreach (var mapping in Mappings)
        {
            var index = mapping.Column is null ? -1 : Columns.IndexOf(mapping.Column);
            mapping.Sample = mapping.Column is null ? "Not mapped: choose a column"
                : row is null || index < 0 || index >= row.Length || string.IsNullOrWhiteSpace(row[index]) ? "(empty in this record)"
                : row[index];
        }
    }

    [RelayCommand]
    private Task ImportDataAsync()
    {
        var path = _dialogs.PickOpenFile("Spreadsheets (*.xlsx;*.xls;*.csv)|*.xlsx;*.xls;*.csv");
        return path is null ? Task.CompletedTask : RunSafeAsync(async () =>
        {
            await _data.LoadFileAsync(path);
            _data.AutoSetup();
        }, "Reading spreadsheet...");
    }

    [RelayCommand]
    private Task ImportFrontAsync() => ImportArtworkAsync(CardSide.Front);

    [RelayCommand]
    private Task ImportBackAsync() => ImportArtworkAsync(CardSide.Back);

    private Task ImportArtworkAsync(CardSide side)
    {
        var path = _dialogs.PickOpenFile("Card artwork (*.png;*.jpg;*.jpeg;*.pdf)|*.png;*.jpg;*.jpeg;*.pdf");
        if (path is null) return Task.CompletedTask;
        return RunSafeAsync(async () =>
        {
            if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                var count = await PdfPageImporter.PageCountAsync(path);
                if (!int.TryParse(PdfPageText, out var page) || page < 1 || page > count)
                    throw new InvalidOperationException($"This PDF has {count} page(s). Enter a page number from 1 to {count}.");
                path = await PdfPageImporter.RenderAsync(path, page, _importFolder);
            }
            var (width, height) = SafeBitmap.OrientedSize(path);
            var editor = _project.Editor;
            var previous = editor.ActiveSide;
            editor.SwitchSide(side);
            editor.AddBackground(path, width, height);
            editor.SwitchSide(previous);
            StatusMessage = $"{side} artwork added as a locked background (proportions kept).";
        }, "Importing artwork...");
    }

    [RelayCommand]
    private void ChoosePhotoFolder()
    {
        if (_dialogs.PickFolder("Folder that photo paths are relative to") is { } folder) _data.SetImageFolder(folder);
    }

    [RelayCommand]
    private void AddAllColumns()
    {
        foreach (var column in Columns.ToList()) _data.AddColumnToCard(column);
    }

    [RelayCommand]
    private void AddColumn(string column) => _data.AddColumnToCard(column);

    [RelayCommand] private void OpenDesigner() => _navigation.NavigateTo<DesignerViewModel>();

    // ---------- mapping profiles ----------
    [RelayCommand]
    private void SaveProfile()
    {
        try
        {
            _profiles.Save(ProfileName, _data.GetPlan().Mapping.Map);
            ProfileNames.Clear();
            foreach (var name in _profiles.Names) ProfileNames.Add(name);
            StatusMessage = "Mapping profile saved.";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { ErrorMessage = ex.Message; }
    }

    [RelayCommand]
    private void ApplyProfile()
    {
        if (SelectedProfile is null || _profiles.Get(SelectedProfile) is not { } map) { ErrorMessage = "Choose a saved profile first."; return; }
        var skipped = new List<string>();
        foreach (var (field, column) in map)
            if (_data.Columns.Contains(column, StringComparer.OrdinalIgnoreCase)) _data.SetColumn(field, column);
            else skipped.Add(column);
        StatusMessage = skipped.Count == 0 ? "Profile applied." : $"Profile applied. Columns not in this file: {string.Join(", ", skipped)}.";
    }

    // ---------- manual corrections ----------
    private Meridian.Core.Models.TabularData? CorrectedTable => _data.Table is null ? null : _overrides.Apply(_data.Table);

    private void LoadEdits()
    {
        Edits.Clear();
        var table = _data.Table;
        if (table is null || PreviewRecord < 0 || PreviewRecord >= table.Rows.Count) return;
        var original = table.Rows[PreviewRecord];
        var saved = _overrides.For(original);
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            var value = saved is not null && saved.TryGetValue(column, out var v) ? v : i < original.Length ? original[i] : string.Empty;
            Edits.Add(new OverrideRow(column, value));
        }
    }

    [RelayCommand] private void SaveCorrections() => StoreCorrections(Edits.ToDictionary(e => e.Column, e => e.Value));

    [RelayCommand] private void RevertCorrections() => StoreCorrections(new Dictionary<string, string>());

    private void StoreCorrections(IReadOnlyDictionary<string, string> values)
    {
        var table = _data.Table;
        if (table is null || PreviewRecord < 0 || PreviewRecord >= table.Rows.Count) return;
        try
        {
            _overrides.Set(table.Columns, table.Rows[PreviewRecord], values);
            LoadEdits();
            RefreshCardPreview();
            RefreshSheetPreview();
            StatusMessage = $"Record {PreviewRecord + 1} updated. The spreadsheet file was not changed.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorMessage = ex.Message; }
    }

    [RelayCommand]
    private void ChooseReplacementPhoto()
    {
        if (SelectedEdit is null) { ErrorMessage = "Select the photo column in the correction list first."; return; }
        var path = _dialogs.PickOpenFile("Photos (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png");
        if (path is null) return;
        var folder = _data.EffectiveImageFolder;
        var relative = folder is null ? path : Path.GetRelativePath(folder, path);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            SelectedEdit.Value = path;
            StatusMessage = "This photo is outside the photo folder. Tick 'Allow full (absolute) photo paths' to use it, then save.";
        }
        else SelectedEdit.Value = relative;
    }

    // ---------- records and preview ----------
    [RelayCommand]
    private void SelectAllRecords()
    {
        foreach (BatchRecordRow r in System.Windows.Data.CollectionViewSource.GetDefaultView(Records)) r.IsSelected = true;
    }
    [RelayCommand] private void SelectNoRecords() { foreach (var r in Records) r.IsSelected = false; }
    [RelayCommand] private void PreviousRecord() { if (PreviewRecord > 0) PreviewRecord--; }
    [RelayCommand] private void NextRecord() { if (PreviewRecord < _data.RecordCount - 1) PreviewRecord++; }
    [RelayCommand] private void ZoomIn() => Zoom = Math.Min(4, Zoom * 1.25);
    [RelayCommand] private void ZoomOut() => Zoom = Math.Max(0.25, Zoom / 1.25);
    [RelayCommand] private void PreviousSheet() { if (SheetPage > 0) SheetPage--; }
    [RelayCommand] private void NextSheet() => SheetPage++;

    private CardDesign BoundDesign(int index, out string issues)
    {
        issues = string.Empty;
        var design = _project.Editor.Design;
        if (_data.Table is null || index < 0 || index >= _data.RecordCount) return design;
        var card = RecordBinder.Bind(design, _data.GetPlan().Mapping, RecordBinder.GetRecord(CorrectedTable!, index),
            _data.EffectiveImageFolder, AllowAbsolutePaths);
        issues = string.Join(Environment.NewLine, card.Issues.Select(i => i.Message));
        return card.Design;
    }

    private bool _previewQueued;

    /// <summary>Queues one redraw behind pending clicks and painting; repeated requests collapse into one.</summary>
    private void RefreshCardPreview()
    {
        RefreshMappingSamples();
        if (_updating) return;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || !dispatcher.CheckAccess()) { RenderCardPreview(); return; }
        if (_previewQueued) return;
        _previewQueued = true;
        dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            _previewQueued = false;
            RenderCardPreview();
        }));
    }

    private void RenderCardPreview()
    {
        try
        {
            var design = BoundDesign(PreviewRecord, out var issues);
            PreviewIssues = issues;
            PreviewLabel = _data.HasData && PreviewRecord >= 0 && PreviewRecord < Records.Count ? Records[PreviewRecord].Label : "Design preview (no data)";
            FrontPreview = _renderer.RenderBitmap(design, CardSide.Front, 150, strict: false);
            BackPreview = PngCardSink.HasContent(design.Back) ? _renderer.RenderBitmap(design, CardSide.Back, 150, strict: false) : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FrontPreview = BackPreview = null;
            PreviewIssues = ex.Message;
        }
    }

    private static double Number(string text, string what) =>
        double.TryParse(text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? v : throw new SheetLayoutException($"'{text}' is not a valid number for {what}.");

    private ExportSides SelectedSides => Sides switch { "Back only" => ExportSides.Back, "Front and back" => ExportSides.FrontAndBack, _ => ExportSides.Front };

    private SheetSettings BuildSheetSettings()
    {
        var margin = Number(MarginText, "the margin");
        var spacing = Number(SpacingText, "the spacing");
        var basis = new SheetSettings
        {
            Paper = CustomPaper ? PaperSize.Custom(Number(PaperWidthText, "the paper width"), Number(PaperHeightText, "the paper height")) : PaperSize.A4,
            MarginLeftMm = margin, MarginTopMm = margin, MarginRightMm = margin, MarginBottomMm = margin,
            SpacingXMm = spacing, SpacingYMm = spacing, CropMarks = CropMarks, Dpi = Dpi
        };
        var size = _project.Editor.Design.Size;
        PaperOrientation? forced = Orientation switch { "Portrait" => PaperOrientation.Portrait, "Landscape" => PaperOrientation.Landscape, _ => null };

        if (CustomGrid)
        {
            if (!int.TryParse(ColumnsText, out var columns) || !int.TryParse(RowsText, out var rows))
                throw new SheetLayoutException("Columns and rows must be whole numbers.");
            var custom = basis with { AutoArrange = false, Columns = columns, Rows = rows, Orientation = forced ?? PaperOrientation.Portrait };
            try { SheetPlanner.CreateGrid(size, custom); }
            catch (SheetLayoutException) when (forced is null) { custom = custom with { Orientation = PaperOrientation.Landscape }; SheetPlanner.CreateGrid(size, custom); }
            return custom;
        }

        var fit = SheetPresets.Fit(size, CardsPerPage, basis);
        if (fit is not null && forced is { } wanted && fit.Orientation != wanted)
        {
            var turned = fit with { Orientation = wanted, Columns = fit.Rows, Rows = fit.Columns };
            SheetPlanner.CreateGrid(size, turned);   // explains why when the forced orientation cannot hold the layout
            return turned;
        }
        if (fit is not null) return fit;
        var best = SheetPresets.LargestFitting(size, basis);
        throw new SheetLayoutException($"{CardsPerPage} cards of {size.WidthMm:0.#} x {size.HeightMm:0.#} mm do not fit on this page without shrinking them." +
            (best is null ? " Choose larger paper or smaller margins." : $" Try {best} cards per page."));
    }

    private void RefreshSheetPreview()
    {
        if (_updating) return;
        SheetPreview = null;
        SheetSummary = string.Empty;
        if (!PrintSheet) return;
        try
        {
            var settings = BuildSheetSettings();
            var grid = SheetPlanner.CreateGrid(_project.Editor.Design.Size, settings);
            var indices = Records.Where(r => r.IsSelected).Select(r => r.Index).ToList();
            if (indices.Count == 0) indices = Enumerable.Range(0, grid.CardsPerSheet).Select(_ => -1).ToList();
            var backs = SelectedSides == ExportSides.FrontAndBack && PngCardSink.HasContent(_project.Editor.Design.Back);
            settings = settings with { PrintBacks = backs, Duplex = backs ? DuplexMode.LongEdge : DuplexMode.None };
            var pages = SheetPlanner.Paginate(indices.Count, grid, settings, indices);
            if (SelectedSides == ExportSides.Back) pages = pages.Select(p => p with { Side = CardSide.Back }).ToList();
            var number = Math.Clamp(SheetPage, 0, pages.Count - 1);
            var page = pages[number];
            var visual = _sheets.DrawSheet(page, grid, settings, i => BoundDesign(i, out _), 150, strict: false);
            var (w, h) = SheetPlanner.SheetPixels(grid, 96);
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            SheetPreview = bitmap;
            SheetSummary = $"Page {number + 1} of {pages.Count} ({page.Side}): {grid.Columns} x {grid.Rows} on {grid.PageWidthMm:0.#} x {grid.PageHeightMm:0.#} mm. " +
                           string.Join(" ", grid.Warnings);
        }
        catch (SheetLayoutException ex) { SheetSummary = ex.Message; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Warning(ex, "Sheet preview failed"); SheetSummary = ex.Message; }
    }

    [RelayCommand] private void RefreshPreview() { RefreshCardPreview(); RefreshSheetPreview(); }

    // ---------- generation ----------
    [RelayCommand]
    private void ChooseOutputFolder()
    {
        if (_dialogs.PickFolder("Choose the output folder (a new folder can be created in this window)") is { } folder) OutputFolder = folder;
    }

    private BatchRequest BuildRequest()
    {
        if (_data.Table is null) throw new InvalidOperationException("Import a spreadsheet first.");
        var plan = _data.GetPlan();
        if (!plan.IsComplete) throw new InvalidOperationException($"Map these fields first: {string.Join(", ", plan.MissingFields)}.");
        return new BatchRequest
        {
            JournalDirectory = Path.Combine(_appRoot, "jobs"),
            Design = _project.Editor.Design, Mapping = plan.Mapping, Table = CorrectedTable!,
            RecordIndices = Records.Where(r => r.IsSelected).Select(r => r.Index).ToList(),
            OutputRoot = OutputFolder.Trim(), ImageBaseDirectory = _data.EffectiveImageFolder, AllowAbsolutePhotoPaths = AllowAbsolutePaths,
            Folders = new BatchFolders(IndividualFolderName.Trim(), SheetFolderName.Trim(), PdfFolderName.Trim(), ReportFolderName.Trim()),
            NameColumns = new[] { NameColumn1, NameColumn2 }.Where(c => !string.IsNullOrEmpty(c)).Select(c => c!).Distinct().ToList(),
            Png = Png, Jpeg = Jpeg, PdfPerCard = PdfPerCard, CombinedPdf = CombinedPdf, Sheets = PrintSheet,
            Sheet = PrintSheet ? BuildSheetSettings() : new SheetSettings(),
            Sides = SelectedSides, SeparateSheetSides = SeparateSheetSides, Dpi = Dpi
        };
    }

    private async Task<BatchPreflightReport> ValidateRequestAsync()
    {
        var request = BuildRequest();
        using var thread = new RenderThread();
        var check = await thread.RunAsync(() => Task.FromResult(CheckWithOverflow(request)));
        Messages.Clear();
        foreach (var p in check.Problems) Messages.Add("Stop: " + p);
        foreach (var e in check.RecordErrors.Take(200)) Messages.Add($"Record {e.RecordIndex + 1} will be left out: {e.Message}");
        foreach (var w in check.Warnings.Take(200)) Messages.Add(w.RecordIndex < 0 ? "Check: " + w.Message : $"Check record {w.RecordIndex + 1}: {w.Message}");
        foreach (var row in Records) row.State = string.Empty;
        foreach (var e in check.RecordErrors) if (e.RecordIndex < Records.Count) Records[e.RecordIndex].State = "Error";
        return new BatchPreflightReport(request, check);
    }

    /// <summary>The file and data checks, plus text that would be cut off (measured with the real fonts).</summary>
    private static PreflightResult CheckWithOverflow(BatchRequest request)
    {
        var check = BatchPreflight.Check(request);
        var warnings = check.Warnings.ToList();
        foreach (var index in request.RecordIndices)
        {
            var card = RecordBinder.Bind(request.Design, request.Mapping, RecordBinder.GetRecord(request.Table, index),
                request.ImageBaseDirectory, request.AllowAbsolutePhotoPaths);
            var cut = card.Design.Front.Elements.Concat(card.Design.Back.Elements).OfType<TextElement>()
                .Any(t => t.Visible && TextPainter.Overflows(t));
            if (cut) warnings.Add(new PreflightIssue(index, "Some text is cut off. Enlarge the box, shrink the font or turn on auto-fit."));
        }
        return check with { Warnings = warnings };
    }

    private sealed record BatchPreflightReport(BatchRequest Request, PreflightResult Check);

    [RelayCommand]
    private Task ValidateRecordsAsync() => RunSafeAsync(async () =>
    {
        var report = await ValidateRequestAsync();
        StatusMessage = $"{report.Check.ValidRecords:N0} valid, {report.Check.RecordErrors.Count:N0} with errors.";
    });

    [RelayCommand]
    private Task GenerateAsync() => RunSafeAsync(async () =>
    {
        if (!_license.CanUseFullFeatures) throw new InvalidOperationException("The trial has ended. Activate a license in About to generate cards.");
        var problems = WorkflowProblems();
        if (problems.Count > 0)
        {
            Messages.Clear();
            foreach (var p in problems) Messages.Add(p.ToString());
            throw new InvalidOperationException($"{problems.Count} item(s) to complete before generating. {problems[0]}");
        }
        var (request, check) = await ValidateRequestAsync();
        if (!check.CanStart) throw new InvalidOperationException(check.Problems.FirstOrDefault() ?? "No valid records. See the messages below.");

        var outputs = new List<string>();
        if (request.Png) outputs.Add("PNG");
        if (request.Jpeg) outputs.Add("JPG");
        if (request.PdfPerCard) outputs.Add("PDF per card");
        if (request.CombinedPdf) outputs.Add("combined card PDF");
        if (request.Sheets) outputs.Add($"printable sheets ({check.EstimatedSheetPages} page(s), {request.Sheet.Paper.Name} {request.Sheet.Orientation}, {request.Sheet.Columns * request.Sheet.Rows} per page)");
        var summary = $"Template: {_project.Name}\nRecords in file: {_data.RecordCount:N0}\nSelected: {request.RecordIndices.Count:N0}\n" +
                      $"Valid: {check.ValidRecords:N0}\nWith errors (left out): {check.RecordErrors.Count:N0}\nSides: {Sides}\n" +
                      $"Output: {string.Join(", ", outputs)}\nFolder: {request.OutputRoot}\n\nGenerate ID cards?";
        if (!_dialogs.Confirm("Generate ID Cards", summary)) return;

        try { File.WriteAllText(_memoryFile, request.OutputRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warning(ex, "Could not remember the output folder"); }

        _cts = new CancellationTokenSource();
        IsGenerating = true;
        StepIndex = 10;
        TotalRecords = SuccessCount = FailedCount = NotProcessedCount = FileCount = PageCount = 0;
        CreatedFiles.Clear();
        ResultText = string.Empty;
        LastReport = LastSheet = null;
        ProgressValue = 0;
        try
        {
            var progress = new Progress<BatchProgress>(p =>
            {
                ProgressMax = Math.Max(1, p.Total);
                ProgressValue = p.Done;
                var current = p.CurrentRecord >= 0 ? $", record {p.CurrentRecord + 1}" : string.Empty;
                ProgressText = $"{p.Stage}: {p.Done:N0} of {p.Total:N0} ({p.Done * 100 / Math.Max(1, p.Total)}%), {p.Total - p.Done:N0} left{current}. " +
                               $"{p.Succeeded:N0} ok, {p.Failed:N0} failed. Saving to {request.OutputRoot}";
            });
            var token = _cts.Token;
            // cards and sheets are drawn on their own thread, with their own renderer, so the window stays responsive
            using var thread = new RenderThread();
            var result = await thread.RunAsync(() =>
            {
                var renderer = new WpfCardRenderer(_barcodes);
                return new BatchRunner(renderer, new WpfSheetComposer(new SheetRenderer(renderer))).RunAsync(request, progress, token);
            });

            Messages.Clear();
            foreach (var r in result.Records.Where(r => !r.Success)) Messages.Add($"Record {r.RecordIndex + 1} failed: {r.Message}");
            foreach (var r in result.Records) if (r.RecordIndex < Records.Count) Records[r.RecordIndex].State = r.Success ? "Done" : "Failed";
            if (result.SheetError is not null) Messages.Add("Print sheets were NOT created: " + result.SheetError);
            if (result.ReportPath.Length == 0) Messages.Add("The report file could not be written.");
            TotalRecords = result.Selected;
            SuccessCount = result.CompletedCards;
            FailedCount = result.FailedCards;
            NotProcessedCount = result.UnprocessedCards;
            FileCount = result.IndividualFiles;
            PageCount = result.SheetPages;
            ShowOutputs(result.Outputs, request.OutputRoot);
            if (result.JournalError is not null) Messages.Add("The job record could not be saved, so this run cannot be recovered after a restart: " + result.JournalError);
            StepIndex = 11;
            LastReport = result.ReportPath.Length == 0 ? null : result.ReportPath;
            LastSheet = result.SheetFiles.FirstOrDefault();
            ResultText = $"{result.Outcome}. Selected {result.Selected:N0}: {result.CompletedCards:N0} completed, {result.FailedCards:N0} failed, " +
                         $"{result.UnprocessedCards:N0} not processed. {result.IndividualFiles:N0} individual file(s), {result.SheetPages:N0} sheet page(s).";
        }
        finally
        {
            IsGenerating = false;
            _cts.Dispose();
            _cts = null;
        }
    }, "Working...");

    [RelayCommand] private void Cancel() => _cts?.Cancel();
    [RelayCommand] private void OpenOutputFolder() => Open(OutputFolder);
    [RelayCommand] private void OpenIndividualCards() => Open(Path.Combine(OutputFolder, IndividualFolderName));
    [RelayCommand] private void OpenReport() => Open(LastReport);
    [RelayCommand] private void OpenSheetPdf() => Open(LastSheet);

    private void Open(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path))) { ErrorMessage = "There is nothing to open yet."; return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { ErrorMessage = ex.Message; }
    }
}
