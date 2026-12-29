using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Core.Cardholders;
using Meridian.Core.Design;
using Meridian.Core.Licensing;
using Meridian.Core.Projects;
using Meridian.Core.Rendering;
using Meridian.Desktop.Helpers;
using Meridian.Desktop.Rendering;
using Meridian.Desktop.Services;
using Serilog;

namespace Meridian.Desktop.ViewModels;

public sealed record CardholderListItem(Cardholder Record, string Name, string Detail);

/// <summary>One input on the cardholder form.</summary>
public sealed partial class FieldEditorViewModel : ObservableObject
{
    private readonly Action _changed;
    [ObservableProperty] private string _newName;

    public FieldEditorViewModel(CardholderField field, string value, PhotoFraming framing, Action changed)
    {
        Field = field;
        _value = value;
        _newName = field.Name;
        _zoom = framing.Zoom;
        _panX = framing.PanX;
        _panY = framing.PanY;
        _changed = changed;
        _problem = string.Empty;
    }

    public CardholderField Field { get; }
    public string Label => Field.Required ? Field.Name + " *" : Field.Name;
    public bool IsImage => Field.Type == FieldType.Image;
    public bool IsText => !IsImage;
    public string Hint => Field.Type switch
    {
        FieldType.Date => "Date as yyyy-MM-dd",
        FieldType.Number => "Number",
        FieldType.Email => "Email address",
        FieldType.Phone => "Phone number",
        _ => string.Empty
    };
    public bool HasPicture => IsImage && Value.Length > 0;
    public PhotoFraming Framing => new(Zoom, PanX, PanY);

    [ObservableProperty] private string _value;
    [ObservableProperty] private double _zoom;
    [ObservableProperty] private double _panX;
    [ObservableProperty] private double _panY;
    [ObservableProperty] private string _problem;

    partial void OnValueChanged(string value)
    {
        Problem = string.Empty;
        OnPropertyChanged(nameof(HasPicture));
        _changed();
    }

    partial void OnZoomChanged(double value) => _changed();
    partial void OnPanXChanged(double value) => _changed();
    partial void OnPanYChanged(double value) => _changed();
}

/// <summary>Individual cardholders: edit one person at a time, preview them on the open design, check, export and print.</summary>
public sealed partial class CardholdersViewModel : ViewModelBase
{
    private const int PreviewDpi = 200;
    private const int OutputDpi = 300;

    private readonly CardholderLibrary _library;
    private readonly ProjectSession _project;
    private readonly IDialogService _dialogs;
    private readonly WpfCardRenderer _renderer;
    private readonly IBarcodeService _barcodes;
    private readonly LicenseService _license;
    private readonly IPrintWindowService _printWindow;
    private readonly DispatcherTimer _refresh;
    private readonly List<string> _importedPhotos = new();
    private readonly ImportMappingStore _mappings;
    private readonly Dictionary<string, (DateTime Stamp, string? Problem)> _decodeChecks = new(StringComparer.OrdinalIgnoreCase);
    private List<Cardholder> _all = new();
    private Cardholder _current = new();
    private CardholderListItem? _selected;
    private bool _loaded;
    private bool _viewVisible;

    public CardholdersViewModel(CardholderLibrary library, ProjectSession project, IDialogService dialogs, WpfCardRenderer renderer,
        IBarcodeService barcodes, LicenseService license, IPrintWindowService printWindow, ImportMappingStore mappings)
    {
        _mappings = mappings;
        _library = library; _project = project; _dialogs = dialogs; _renderer = renderer;
        _barcodes = barcodes; _license = license; _printWindow = printWindow;
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _refresh.Tick += (_, _) => { _refresh.Stop(); RefreshPreview(); };
        _project.Editor.Changed += (_, _) => QueuePreview();
    }

    public ObservableCollection<CardholderListItem> Records { get; } = new();
    public ObservableCollection<FieldEditorViewModel> Editors { get; } = new();
    public ObservableCollection<QualityIssue> Issues { get; } = new();
    public Array FieldTypes { get; } = Enum.GetValues(typeof(FieldType));

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _newFieldName = string.Empty;
    [ObservableProperty] private FieldType _newFieldType = FieldType.Text;
    [ObservableProperty] private bool _newFieldRequired;
    [ObservableProperty] private BitmapSource? _previewImage;
    [ObservableProperty] private bool _showBack;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _checkSummary = string.Empty;
    [ObservableProperty] private string _undefinedFieldsText = string.Empty;
    [ObservableProperty] private bool _hasUndefinedFields;

    public bool HasFields => Editors.Count > 0;
    public bool HasNoFields => Editors.Count == 0;
    public bool HasNoRecords => Records.Count == 0;
    public string EmptyListText => _all.Count == 0 ? "No cardholders saved yet." : "Nothing matches the search.";
    public string EditorTitle => (_current.Id == 0 ? "New cardholder" : Build().DisplayName(_library.Fields)) + (IsDirty ? " *" : string.Empty);

    public CardholderListItem? SelectedRecord
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected) || value is null) return;
            if (!IsDirty) Select(value);
            else _ = SwitchToAsync(value);
        }
    }

    private void Select(CardholderListItem item)
    {
        _selected = item;
        Show(item.Record);
        OnPropertyChanged(nameof(SelectedRecord));
    }

    private async Task SwitchToAsync(CardholderListItem target)
    {
        // let the list finish its selection change before asking
        await Task.Yield();
        if (await ResolveUnsavedAsync())
        {
            // saving rebuilds the list, so find the record again
            var item = Records.FirstOrDefault(r => r.Record.Id == target.Record.Id);
            if (item is not null) Select(item);
        }
        else OnPropertyChanged(nameof(SelectedRecord));
    }

    /// <summary>Offers Save, Discard or Cancel for a changed form. False means stay on it.</summary>
    public async Task<bool> ResolveUnsavedAsync()
    {
        FocusCommit.CommitFocusedText();
        if (!IsDirty) return true;
        switch (_dialogs.AskSave("Unsaved cardholder", "This cardholder has changes that are not saved. Save them?"))
        {
            case SavePromptResult.Save:
                await SaveAsync();
                return !IsDirty;   // stays dirty when validation refused it
            case SavePromptResult.Discard:
                Show(_current);
                return true;
            default:
                return false;
        }
    }

    public override Task InitializeAsync()
    {
        if (_loaded) { QueuePreview(); return Task.CompletedTask; }
        return RunSafeAsync(async () =>
        {
            await _library.ReloadFieldsAsync();
            _all = (await _library.ListAsync()).ToList();
            _loaded = true;
            FilterList();
            Show(_all.FirstOrDefault() ?? new Cardholder());
        }, "Loading cardholders...");
    }

    /// <summary>The view reports whether it is on screen, so the preview is not redrawn while the designer is in use.</summary>
    public void SetViewVisible(bool visible)
    {
        _viewVisible = visible;
        if (visible) QueuePreview(); else _refresh.Stop();
    }

    // ---------- list and form ----------

    partial void OnSearchTextChanged(string value) => FilterList();
    partial void OnShowBackChanged(bool value) => QueuePreview();
    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(EditorTitle));

    private void FilterList()
    {
        var needle = SearchText.Trim();
        Records.Clear();
        foreach (var record in _all)
        {
            if (needle.Length > 0 && !record.Values.Values.Any(v => v.Contains(needle, StringComparison.CurrentCultureIgnoreCase))) continue;
            var name = record.DisplayName(_library.Fields);
            var detail = _library.Fields.Where(f => f.Type != FieldType.Image).Select(f => record.ValueOf(f.Id))
                .FirstOrDefault(v => v.Length > 0 && v != name) ?? string.Empty;
            Records.Add(new CardholderListItem(record, name, detail));
        }
        _selected = Records.FirstOrDefault(r => r.Record.Id == _current.Id && _current.Id != 0);
        OnPropertyChanged(nameof(SelectedRecord));
        OnPropertyChanged(nameof(HasNoRecords));
        OnPropertyChanged(nameof(EmptyListText));
    }

    private void Show(Cardholder record)
    {
        DiscardImportedPhotos();
        _current = record;
        BuildEditors(record);
        IsDirty = false;
        ErrorMessage = null;
        _selected = Records.FirstOrDefault(r => r.Record.Id == record.Id && record.Id != 0);
        OnPropertyChanged(nameof(SelectedRecord));
        OnPropertyChanged(nameof(EditorTitle));
        QueuePreview();
    }

    private void BuildEditors(Cardholder record)
    {
        Editors.Clear();
        foreach (var field in _library.Fields)
            Editors.Add(new FieldEditorViewModel(field, record.ValueOf(field.Id),
                record.Framing.TryGetValue(field.Id, out var framing) ? framing : new PhotoFraming(), OnEdited));
        OnPropertyChanged(nameof(HasFields));
        OnPropertyChanged(nameof(HasNoFields));
    }

    private void OnEdited()
    {
        IsDirty = true;
        StatusMessage = null;
        QueuePreview();
    }

    /// <summary>The record as currently typed (saved or not).</summary>
    private Cardholder Build()
    {
        var values = _current.Values.ToDictionary(kv => kv.Key, kv => kv.Value);   // keeps values of removed fields
        var framing = _current.Framing.ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var editor in Editors)
        {
            values[editor.Field.Id] = editor.Value ?? string.Empty;
            if (editor.IsImage) framing[editor.Field.Id] = editor.Framing;
        }
        return _current with { Values = values, Framing = framing };
    }

    private void DiscardImportedPhotos()
    {
        if (_importedPhotos.Count == 0) return;
        var candidates = _importedPhotos.ToList();
        _importedPhotos.Clear();
        _ = CleanUpPhotosAsync(candidates);
    }

    private async Task CleanUpPhotosAsync(IReadOnlyList<string> candidates)
    {
        try { await _library.DeleteUnusedPhotosAsync(candidates); }
        catch (Exception ex) { Log.Warning(ex, "Could not remove unused photo copies"); }
    }

    // ---------- record commands ----------

    [RelayCommand]
    private async Task NewAsync()
    {
        if (!await ResolveUnsavedAsync()) return;
        Show(new Cardholder());
        StatusMessage = "Fill in the details and press Save.";
    }

    [RelayCommand]
    private Task SaveAsync() => RunSafeAsync(async () =>
    {
        var record = Build();
        var errors = CardholderValidator.Validate(_library.Fields, record);
        foreach (var editor in Editors)
            editor.Problem = errors.FirstOrDefault(e => e.FieldId == editor.Field.Id)?.Message ?? string.Empty;
        if (errors.Count > 0) { ErrorMessage = "Not saved. Correct the highlighted fields."; return; }
        if (_library.Fields.Count == 0) { ErrorMessage = "Add at least one field first."; return; }

        var replaced = ImageValues(_current).Concat(_importedPhotos).ToList();
        var saved = await _library.SaveAsync(record);
        _importedPhotos.Clear();
        await _library.DeleteUnusedPhotosAsync(replaced);
        _all = (await _library.ListAsync()).ToList();
        _current = saved;
        IsDirty = false;
        SearchText = string.Empty;
        FilterList();
        Show(_all.First(c => c.Id == saved.Id));
        StatusMessage = "Saved.";
    });

    private IEnumerable<string> ImageValues(Cardholder record) =>
        _library.Fields.Where(f => f.Type == FieldType.Image).Select(f => record.ValueOf(f.Id)).Where(v => v.Length > 0);

    [RelayCommand]
    private Task DuplicateAsync()
    {
        if (_current.Id == 0 || IsDirty) { ErrorMessage = "Save this cardholder before duplicating it."; return Task.CompletedTask; }
        return RunSafeAsync(async () =>
        {
            var copy = await _library.DuplicateAsync(_current);
            _all = (await _library.ListAsync()).ToList();
            SearchText = string.Empty;
            _current = copy;
            FilterList();
            Show(copy);
            StatusMessage = "Duplicated. Change what differs and press Save.";
        });
    }

    [RelayCommand]
    private Task DeleteAsync()
    {
        if (_current.Id == 0) { ErrorMessage = "This cardholder has not been saved."; return Task.CompletedTask; }
        if (!_dialogs.Confirm("Delete cardholder", $"Delete '{_current.DisplayName(_library.Fields)}'? This cannot be undone.")) return Task.CompletedTask;
        return RunSafeAsync(async () =>
        {
            IsDirty = false;
            await _library.DeleteAsync(_current);
            _all = (await _library.ListAsync()).ToList();
            _current = new Cardholder();
            FilterList();
            Show(_all.FirstOrDefault() ?? new Cardholder());
            StatusMessage = "Deleted.";
        });
    }

    [RelayCommand]
    private void Revert()
    {
        Show(_current);
        StatusMessage = "Changes discarded.";
    }

    // ---------- pictures ----------

    [RelayCommand]
    private Task ChooseImageAsync(FieldEditorViewModel? editor)
    {
        if (editor is null) return Task.CompletedTask;
        var path = _dialogs.PickOpenFile(PhotoStore.DialogFilter);
        if (path is null) return Task.CompletedTask;
        return RunSafeAsync(async () =>
        {
            var name = await Task.Run(() => _library.Photos.Import(path));
            try
            {
                await Task.Run(() => SafeBitmap.Load(_library.Photos.PathOf(name)!, downscale: true));   // proves the picture really decodes
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException or ArgumentException or FileFormatException or System.Runtime.InteropServices.COMException)
            {
                _library.Photos.Delete(name);
                throw new CardholderException("This picture is damaged or cannot be shown. Choose another file.", ex);
            }
            _importedPhotos.Add(name);
            editor.Zoom = 1; editor.PanX = 0; editor.PanY = 0;
            editor.Value = name;
        }, "Copying picture...");
    }

    [RelayCommand]
    private void RemoveImage(FieldEditorViewModel? editor)
    {
        if (editor is not null) editor.Value = string.Empty;
    }

    // ---------- import and backup ----------

    [RelayCommand]
    private async Task ImportSpreadsheetAsync()
    {
        if (!await ResolveUnsavedAsync()) return;
        await _library.ReloadFieldsAsync();
        if (_library.Fields.Count == 0) { ErrorMessage = "Add cardholder fields first (for example the standard fields)."; return; }
        var vm = new CardImportViewModel(_library, _dialogs, _mappings);
        new Views.CardImportWindow { DataContext = vm, Owner = System.Windows.Application.Current.MainWindow }.ShowDialog();
        if (vm.Imported) await ReloadRecordsAsync();
    }

    [RelayCommand]
    private async Task BackupAsync()
    {
        if (!await ResolveUnsavedAsync()) return;
        var path = _dialogs.PickSaveFile(CardholderArchive.DialogFilter, "cardholders" + CardholderArchive.Extension);
        if (path is null) return;
        await RunSafeAsync(async () =>
        {
            var mapping = _mappings.Load();
            var problems = await CardholderArchive.ExportAsync(_library, path, mapping);
            StatusMessage = "Backup written to " + System.IO.Path.GetFileName(path) + ".";
            if (problems.Count > 0) ErrorMessage = string.Join(Environment.NewLine, problems.Take(12));
        }, "Writing backup...");
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (!await ResolveUnsavedAsync()) return;
        var path = _dialogs.PickOpenFile(CardholderArchive.DialogFilter);
        if (path is null) return;
        var choice = _dialogs.AskSave("Restore cardholders",
            "If a person in the backup has the same ID Number as a saved one, update the saved one?" + Environment.NewLine +
            "Yes: update. No: keep the saved one and skip. Cancel: do not restore.");
        if (choice == SavePromptResult.Cancel) return;
        await RunSafeAsync(async () =>
        {
            var (report, mapping) = await CardholderArchive.ImportAsync(_library, path, "ID Number",
                choice == SavePromptResult.Save ? DuplicatePolicy.Update : DuplicatePolicy.Skip);
            if (mapping is not null) _mappings.Save(mapping);
            await ReloadRecordsAsync();
            StatusMessage = $"Restored: {report.Added} added, {report.Updated} updated, {report.Skipped} skipped, {report.Failed} failed.";
            if (report.Problems.Count > 0) ErrorMessage = string.Join(Environment.NewLine, report.Problems.Take(12));
        }, "Restoring...");
    }

    private async Task ReloadRecordsAsync()
    {
        await _library.ReloadFieldsAsync();
        _all = (await _library.ListAsync()).ToList();
        _current = _all.FirstOrDefault(c => c.Id == _current.Id) ?? _all.FirstOrDefault() ?? new Cardholder();
        SearchText = string.Empty;
        FilterList();
        Show(_current);
    }

    // ---------- fields ----------

    [RelayCommand]
    private Task MoveFieldUpAsync(FieldEditorViewModel? editor) =>
        editor is null ? Task.CompletedTask : ChangeFieldsAsync(() => _library.MoveFieldAsync(editor.Field.Id, -1));

    [RelayCommand]
    private Task MoveFieldDownAsync(FieldEditorViewModel? editor) =>
        editor is null ? Task.CompletedTask : ChangeFieldsAsync(() => _library.MoveFieldAsync(editor.Field.Id, 1));

    [RelayCommand]
    private Task RenameFieldAsync(FieldEditorViewModel? editor)
    {
        if (editor is null) return Task.CompletedTask;
        var oldName = editor.Field.Name;
        var newName = editor.NewName.Trim();
        if (newName == oldName) return Task.CompletedTask;
        return ChangeFieldsAsync(async () =>
        {
            await _library.RenameFieldAsync(editor.Field.Id, newName);
            var renamed = DesignFieldRename.Apply(_project.Editor.Design, oldName, newName);
            if (!ReferenceEquals(renamed, _project.Editor.Design) && _dialogs.Confirm("Rename field",
                    $"The open design uses '{oldName}'. Update it to '{newName}'? Other saved projects and templates are not changed."))
                _project.Editor.ReplaceDesign(renamed);
        });
    }

    [RelayCommand]
    private Task AddFieldAsync() => ChangeFieldsAsync(async () =>
    {
        await _library.AddFieldAsync(NewFieldName, NewFieldType, NewFieldRequired);
        NewFieldName = string.Empty;
        NewFieldRequired = false;
    });

    [RelayCommand]
    private Task AddStandardFieldsAsync() => ChangeFieldsAsync(() => _library.AddStandardFieldsAsync());

    [RelayCommand]
    private Task ToggleRequiredAsync(FieldEditorViewModel? editor) =>
        editor is null ? Task.CompletedTask : ChangeFieldsAsync(() => _library.SetRequiredAsync(editor.Field, !editor.Field.Required));

    [RelayCommand]
    private Task DeleteFieldAsync(FieldEditorViewModel? editor)
    {
        if (editor is null || !_dialogs.Confirm("Remove field", $"Remove the field '{editor.Field.Name}'? Saved values are kept and return if you add a field with the same name and type. Designs bound to it will report it as missing."))
            return Task.CompletedTask;
        return ChangeFieldsAsync(() => _library.DeleteFieldAsync(editor.Field.Id));
    }

    [RelayCommand]
    private Task AddMissingFieldsAsync() => ChangeFieldsAsync(async () =>
    {
        foreach (var missing in CardholderBinding.UndefinedFields(_project.Editor.Design, _library.Fields))
        {
            var type = missing.Use == Meridian.Core.Records.BoundFieldUse.Image ? FieldType.Image : FieldType.Text;
            await _library.AddFieldAsync(missing.Name, type, required: false);
        }
    });

    /// <summary>Changes the field list while keeping whatever is typed in the form.</summary>
    private Task ChangeFieldsAsync(Func<Task> change) => RunSafeAsync(async () =>
    {
        var typed = Build();
        var dirty = IsDirty;
        try { await change(); }
        finally
        {
            BuildEditors(typed);
            IsDirty = dirty;
            FilterList();
            QueuePreview();
        }
    });

    // ---------- preview and checks ----------

    private void QueuePreview()
    {
        if (!_viewVisible || !_loaded) return;
        _refresh.Stop();
        _refresh.Start();
    }

    private IReadOnlyList<QualityIssue> Check() =>
        QualityCheck.Run(_project.Editor.Design, _library.Fields, Build(), _library.Photos.Folder, TextPainter.Overflows,
            _barcodes, DecodeProblem, OutputDpi);

    /// <summary>The renderer's own decode, so a picture that would stop export is reported first.</summary>
    private string? DecodeProblem(string path)
    {
        var stamp = System.IO.File.GetLastWriteTimeUtc(path);
        if (_decodeChecks.TryGetValue(path, out var known) && known.Stamp == stamp) return known.Problem;
        string? problem = null;
        try { SafeBitmap.Load(path, downscale: true); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        _decodeChecks[path] = (stamp, problem);
        return problem;
    }

    private void RefreshPreview()
    {
        try
        {
            var design = _project.Editor.Design;
            var undefined = CardholderBinding.UndefinedFields(design, _library.Fields);
            HasUndefinedFields = undefined.Count > 0;
            UndefinedFieldsText = "The design uses fields you have not defined: " + string.Join(", ", undefined.Select(f => f.Name));

            Issues.Clear();
            foreach (var issue in Check()) Issues.Add(issue);
            var errors = Issues.Count(i => i.Severity == QualitySeverity.Error);
            CheckSummary = Issues.Count == 0 ? "No problems found." : $"{errors} error(s), {Issues.Count - errors} warning(s)";

            var card = CardholderBinding.Bind(design, _library.Fields, Build(), _library.Photos.Folder);
            PreviewImage = _renderer.RenderBitmap(card.Design, ShowBack ? CardSide.Back : CardSide.Front, PreviewDpi, strict: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warning(ex, "Cardholder preview failed");
            PreviewImage = null;
            CheckSummary = "The preview could not be drawn: " + ex.Message;
        }
    }

    // ---------- output ----------

    /// <summary>Stops on errors and asks about warnings. Returns the bound design when output may go ahead.</summary>
    private Meridian.Core.Records.BoundCard? PrepareOutput()
    {
        ErrorMessage = null;
        FocusCommit.CommitFocusedText();
        if (!_license.CanUseFullFeatures) { ErrorMessage = "The trial has ended. Activate a license in About to export or print."; return null; }
        var issues = Check();
        var errors = issues.Where(i => i.Severity == QualitySeverity.Error).ToList();
        if (errors.Count > 0)
        {
            ErrorMessage = "Fix these first:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Take(8).Select(i => i.Message));
            return null;
        }
        if (issues.Count > 0 && !_dialogs.Confirm("Check warnings",
                string.Join(Environment.NewLine, issues.Take(10).Select(i => i.Message)) + Environment.NewLine + Environment.NewLine + "Continue anyway?"))
            return null;
        return CardholderBinding.Bind(_project.Editor.Design, _library.Fields, Build(), _library.Photos.Folder);
    }

    [RelayCommand] private Task ExportPngAsync() => ExportAsync(CardImageFormat.Png);
    [RelayCommand] private Task ExportPdfAsync() => ExportAsync(CardImageFormat.Pdf);

    private Task ExportAsync(CardImageFormat format)
    {
        var card = PrepareOutput();
        if (card is null) return Task.CompletedTask;
        var folder = _dialogs.PickFolder("Choose where to save the card");
        if (folder is null) return Task.CompletedTask;
        var name = Build().DisplayName(_library.Fields);
        return RunSafeAsync(async () =>
        {
            var options = new CardOutputOptions(folder, format, OutputDpi, ExportSides.FrontAndBack, CombinePdf: false);
            using var sink = new ExportCardSink(_renderer, options, _ => name, _barcodes);
            await sink.WriteAsync(card, CancellationToken.None);
            StatusMessage = "Saved " + string.Join(", ", sink.WrittenFiles.Select(Path.GetFileName));
        }, "Rendering...");
    }

    [RelayCommand]
    private void Print()
    {
        var card = PrepareOutput();
        if (card is not null) _printWindow.ShowCard(card.Design, Build().DisplayName(_library.Fields));
    }
}
