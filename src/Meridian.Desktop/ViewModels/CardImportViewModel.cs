using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Cardholders;
using Meridian.Core.Records;
using Meridian.Desktop.Services;

namespace Meridian.Desktop.ViewModels;

public sealed record ColumnChoice(int Index, string Name);

public sealed partial class FieldMapRow : ObservableObject
{
    private readonly Action _changed;
    public FieldMapRow(CardholderField field, ColumnChoice selected, string note, Action changed)
    {
        Field = field; _selected = selected; Note = note; _changed = changed;
    }
    public CardholderField Field { get; }
    public string Label => Field.Required ? Field.Name + " *" : Field.Name;
    public string Note { get; }
    [ObservableProperty] private ColumnChoice _selected;
    partial void OnSelectedChanged(ColumnChoice value) => _changed();
}

public sealed record PreviewRow(int Index, int Number, string Action, string Values, string Photos, string Problems);

/// <summary>Spreadsheet import: choose a file, adjust the mapping, preview, then confirm.</summary>
public sealed partial class CardImportViewModel : ViewModelBase
{
    private readonly CardholderLibrary _library;
    private readonly IDialogService _dialogs;
    private readonly ImportMappingStore _mappings;
    private readonly Dictionary<(int Row, long FieldId), string> _manual = new();
    private LoadedSource? _source;
    private IReadOnlyList<ImportRow> _rows = Array.Empty<ImportRow>();
    private bool _loading;

    public CardImportViewModel(CardholderLibrary library, IDialogService dialogs, ImportMappingStore mappings)
    {
        _library = library; _dialogs = dialogs; _mappings = mappings;
        ImageFields = library.Fields.Where(f => f.Type == FieldType.Image).ToList();
        _manualField = ImageFields.FirstOrDefault();
    }

    public ObservableCollection<SheetInfo> Sheets { get; } = new();
    public ObservableCollection<ColumnChoice> Columns { get; } = new();
    public ObservableCollection<FieldMapRow> Map { get; } = new();
    public ObservableCollection<PreviewRow> Rows { get; } = new();
    public ObservableCollection<CardholderField> KeyFields { get; } = new();
    public IReadOnlyList<CardholderField> ImageFields { get; }
    public Array Policies { get; } = Enum.GetValues(typeof(DuplicatePolicy));

    [ObservableProperty] private string _fileName = "No file chosen.";
    [ObservableProperty] private SheetInfo? _selectedSheet;
    [ObservableProperty] private string _photoFolder = string.Empty;
    [ObservableProperty] private CardholderField? _keyField;
    [ObservableProperty] private DuplicatePolicy _duplicates = DuplicatePolicy.Skip;
    [ObservableProperty] private PreviewRow? _selectedRow;
    [ObservableProperty] private CardholderField? _manualField;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private bool _canImport;

    /// <summary>True once anything was stored, so the caller reloads its list.</summary>
    public bool Imported { get; private set; }

    partial void OnSelectedSheetChanged(SheetInfo? value)
    {
        if (!_loading && value is not null && _source is not null) _ = LoadAsync(_source.Path, value.Index);
    }
    partial void OnPhotoFolderChanged(string value) => Invalidate();
    partial void OnKeyFieldChanged(CardholderField? value) => Invalidate();
    partial void OnDuplicatesChanged(DuplicatePolicy value) => Invalidate();

    private void Invalidate()
    {
        CanImport = false;
        Rows.Clear();
        Summary = _source is null ? string.Empty : "Press Preview to check the records.";
    }

    [RelayCommand]
    private Task ChooseFileAsync()
    {
        var path = _dialogs.PickOpenFile("Spreadsheets (*.xlsx;*.csv;*.xls)|*.xlsx;*.csv;*.xls");
        return path is null ? Task.CompletedTask : LoadAsync(path, 0);
    }

    [RelayCommand]
    private void ChooseFolder()
    {
        if (_dialogs.PickFolder("Choose the folder that holds the photos") is { } folder) PhotoFolder = folder;
    }

    private Task LoadAsync(string path, int sheet) => RunSafeAsync(async () =>
    {
        _source = null;
        _manual.Clear();
        Map.Clear();
        Invalidate();
        var source = await DataSourceLoader.LoadAsync(path, sheet);
        _loading = true;
        try
        {
            _source = source;
            FileName = System.IO.Path.GetFileName(source.Path);
            Sheets.Clear();
            foreach (var s in source.Sheets) Sheets.Add(s);
            SelectedSheet = Sheets.FirstOrDefault(s => s.Index == source.SheetIndex);
            if (PhotoFolder.Length == 0) PhotoFolder = System.IO.Path.GetDirectoryName(source.Path) ?? string.Empty;

            Columns.Clear();
            Columns.Add(new ColumnChoice(-1, "(not mapped)"));
            for (var i = 0; i < source.Table.Columns.Count; i++) Columns.Add(new ColumnChoice(i, source.Table.Columns[i]));
            foreach (var suggestion in CardholderImport.Suggest(_library.Fields, source.Table.Columns, _mappings.Load()))
                Map.Add(new FieldMapRow(_library.Fields.First(f => f.Id == suggestion.FieldId),
                    Columns[(suggestion.Column ?? -1) + 1], suggestion.Note, Invalidate));
            KeyFields.Clear();
            foreach (var f in _library.Fields.Where(f => f.Type != FieldType.Image)) KeyFields.Add(f);
            KeyField = KeyFields.FirstOrDefault(f => f.Name.Equals("ID Number", StringComparison.OrdinalIgnoreCase)
                && Map.Any(m => m.Field.Id == f.Id && m.Selected.Index >= 0));
        }
        finally { _loading = false; }
        Invalidate();
        var used = Map.Select(m => m.Selected.Index).ToHashSet();
        var unused = source.Table.Columns.Where((_, i) => !used.Contains(i)).ToList();
        if (unused.Count > 0) StatusMessage = "Columns not used unless you map them: " + string.Join(", ", unused.Take(12));
    }, "Reading the spreadsheet...");

    [RelayCommand]
    private void ClearKeyField() => KeyField = null;

    private ImportOptions Options() => new(
        Map.Where(m => m.Selected is { Index: >= 0 }).ToDictionary(m => m.Field.Id, m => m.Selected.Index),
        PhotoFolder, KeyField?.Id, Duplicates, new Dictionary<(int, long), string>(_manual));

    [RelayCommand]
    private Task PreviewAsync() => RunSafeAsync(BuildPreviewAsync, "Checking records...");

    private async Task BuildPreviewAsync()
    {
        CanImport = false;
        Rows.Clear();
        if (_source is null) { ErrorMessage = "Choose a spreadsheet first."; return; }
        var options = Options();
        var table = _source.Table;
        var problems = CardholderImport.MappingProblems(_library.Fields, table, options);
        if (problems.Count > 0) { ErrorMessage = string.Join(Environment.NewLine, problems); return; }

        var existing = await _library.ListAsync();
        _rows = await Task.Run(() => CardholderImport.Preview(_library.Fields, table, options, existing));
        var names = _library.Fields.ToDictionary(f => f.Id, f => f);
        foreach (var row in _rows)
            Rows.Add(new PreviewRow(row.Row, row.Row + 1, row.Action.ToString(),
                string.Join(" | ", row.Values.Where(kv => names[kv.Key].Type != FieldType.Image).Select(kv => kv.Value)),
                string.Join(", ", row.Photos.Select(p => $"{names[p.FieldId].Name}: {p.Status}")),
                string.Join(" ", row.Problems)));

        int Count(ImportAction a) => _rows.Count(r => r.Action == a);
        Summary = $"{Count(ImportAction.Add)} to add, {Count(ImportAction.Update)} to update, {Count(ImportAction.Skip)} to skip, " +
                  $"{Count(ImportAction.Rejected)} rejected; {_rows.Count(r => r.Photos.Any(p => p.Status is not (PhotoStatus.Matched or PhotoStatus.NotGiven)))} with photo problems.";
        CanImport = Count(ImportAction.Add) + Count(ImportAction.Update) > 0;
    }

    [RelayCommand]
    private Task ChoosePhotoAsync()
    {
        if (SelectedRow is not { } row || ManualField is not { } field) { ErrorMessage = "Select a previewed record first."; return Task.CompletedTask; }
        var path = _dialogs.PickOpenFile(PhotoStore.DialogFilter);
        if (path is null) return Task.CompletedTask;
        _manual[(row.Index, field.Id)] = path;
        return RunSafeAsync(async () =>
        {
            await BuildPreviewAsync();
            SelectedRow = Rows.FirstOrDefault(r => r.Index == row.Index);
        }, "Checking records...");
    }

    [RelayCommand]
    private Task ImportAsync()
    {
        if (!CanImport || _source is null) return Task.CompletedTask;
        if (!_dialogs.Confirm("Import cardholders", Summary + Environment.NewLine + Environment.NewLine + "Import now? Rejected records are left out."))
            return Task.CompletedTask;
        return RunSafeAsync(async () =>
        {
            CanImport = false;
            Imported = true;
            var result = await _library.ImportAsync(_rows);
            _mappings.Save(Map.Where(m => m.Selected.Index >= 0).ToDictionary(m => m.Field.Name, m => m.Selected.Name));
            Summary = $"Imported: {result.Added} added, {result.Updated} updated, {result.Skipped} skipped, {result.Rejected} rejected.";
            if (result.Problems.Count > 0) ErrorMessage = string.Join(Environment.NewLine, result.Problems.Take(20));
        }, "Importing...");
    }
}
