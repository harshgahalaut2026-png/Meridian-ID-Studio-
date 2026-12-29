using Meridian.Core.Design;
using Meridian.Core.Models;
using Meridian.Core.Projects;

namespace Meridian.Core.Records;

/// <summary>
/// The spreadsheet currently attached to the open project: the loaded records, the field mapping and the record being previewed.
/// It keeps the project's <see cref="DataSourceSettings"/> up to date (so saving the project stores them) and reloads the data when
/// a project is opened or recovered. UI-independent so it can be unit tested.
/// </summary>
public sealed class CardDataSession
{
    private readonly ProjectSession _project;
    private ColumnMapping _explicitMapping = new();
    private string? _imageFolder;
    private int _sheetIndex;
    private string? _sheetName;
    private int _loadGeneration;
    private bool _restoring;

    public CardDataSession(ProjectSession project)
    {
        _project = project;
        _project.ProjectReplaced += (_, _) => RestoreFromProject();
        RestoreFromProject();
    }

    /// <summary>Full path of the spreadsheet, kept even while the file is missing so saving the project does not lose the reference.</summary>
    public string? SourcePath { get; private set; }
    public IReadOnlyList<SheetInfo> Sheets { get; private set; } = Array.Empty<SheetInfo>();
    public TabularData? Table { get; private set; }
    public int CurrentIndex { get; private set; }

    /// <summary>Why the project's data file could not be loaded (missing or damaged); null when everything is fine.</summary>
    public string? LoadProblem { get; private set; }

    /// <summary>True when the project refers to a data file that cannot be found.</summary>
    public bool SourceMissing { get; private set; }

    /// <summary>The most recent (re)load, so callers and tests can wait for it.</summary>
    public Task LastLoad { get; private set; } = Task.CompletedTask;

    /// <summary>Bumped whenever data, mapping, image folder or current record change. Lets views cache work per version.</summary>
    public int Version { get; private set; }

    public event EventHandler? Changed;

    public bool HasData => Table is not null;
    public int RecordCount => Table?.Rows.Count ?? 0;
    public IReadOnlyList<string> Columns => Table?.Columns ?? Array.Empty<string>();
    public int SheetIndex => _sheetIndex;
    public string? SheetName => _sheetName;
    public ColumnMapping ExplicitMapping => _explicitMapping;

    /// <summary>Folder bound image names are relative to: the user's choice, otherwise the spreadsheet's folder.</summary>
    public string? EffectiveImageFolder =>
        !string.IsNullOrWhiteSpace(_imageFolder) ? _imageFolder
        : !string.IsNullOrWhiteSpace(SourcePath) ? Path.GetDirectoryName(SourcePath) : null;

    public string? ImageFolder => _imageFolder;

    // ---------- loading ----------

    /// <summary>
    /// Loads a file (the first sheet, or the given one). On failure the previously loaded data stays in place and the
    /// exception (<see cref="DataSourceException"/>) is thrown to the caller.
    /// </summary>
    public async Task LoadFileAsync(string path, int sheetIndex = 0, string? sheetName = null, CancellationToken ct = default)
    {
        var generation = Interlocked.Increment(ref _loadGeneration);
        var loaded = await DataSourceLoader.LoadAsync(path, sheetIndex, sheetName, ct).ConfigureAwait(true);
        if (generation != Volatile.Read(ref _loadGeneration)) return;   // a newer load already replaced this one
        ApplyLoaded(loaded, resetPosition: !string.Equals(SourcePath, loaded.Path, StringComparison.OrdinalIgnoreCase));
        Persist();
    }

    /// <summary>Reads the chosen worksheet of the current file.</summary>
    public Task SelectSheetAsync(int sheetIndex, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(SourcePath)) throw new DataSourceException("No data file is open.");
        return LoadFileAsync(SourcePath, sheetIndex, null, ct);
    }

    /// <summary>Re-reads the current file and sheet (for example after editing the spreadsheet in Excel).</summary>
    public Task RefreshAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(SourcePath)) throw new DataSourceException("No data file is open.");
        return LoadFileAsync(SourcePath, _sheetIndex, _sheetName, ct);
    }

    /// <summary>Detaches the spreadsheet from the project (mappings go with it).</summary>
    public void Clear()
    {
        Interlocked.Increment(ref _loadGeneration);
        SourcePath = null; Sheets = Array.Empty<SheetInfo>(); Table = null; CurrentIndex = 0;
        _sheetIndex = 0; _sheetName = null; _imageFolder = null; _explicitMapping = new();
        LoadProblem = null; SourceMissing = false;
        Persist();
    }

    private void ApplyLoaded(LoadedSource loaded, bool resetPosition)
    {
        SourcePath = loaded.Path;
        Sheets = loaded.Sheets;
        _sheetIndex = loaded.SheetIndex;
        _sheetName = loaded.Sheets.Count > 1 ? loaded.SheetName : null;   // CSV's single pseudo-sheet has no meaningful name
        Table = loaded.Table;
        LoadProblem = null;
        SourceMissing = false;
        CurrentIndex = resetPosition ? 0 : Math.Clamp(CurrentIndex, 0, Math.Max(0, loaded.Table.Rows.Count - 1));
        Touch();
    }

    // ---------- mapping and options ----------

    public void SetColumn(string field, string? column)
    {
        _explicitMapping = _explicitMapping.With(field, column);
        Persist();
    }

    /// <summary>Forgets all manual choices so every field is matched by name again.</summary>
    public void ResetMapping()
    {
        _explicitMapping = new ColumnMapping();
        Persist();
    }

    public void SetImageFolder(string? folder)
    {
        _imageFolder = string.IsNullOrWhiteSpace(folder) ? null : folder;
        Persist();
    }

    public MappingPlan GetPlan() => MappingPlanner.Build(_project.Editor.Design, _explicitMapping, Columns);

    /// <summary>
    /// Puts a spreadsheet column on the side of the card being edited: a picture frame for photo columns, otherwise text.
    /// Returns false when the design already uses a field of that name.
    /// </summary>
    public bool AddColumnToCard(string column)
    {
        if (GetPlan().Entries.Any(e => string.Equals(e.Field, column, StringComparison.OrdinalIgnoreCase))) return false;
        var size = _project.Editor.Design.Size;
        var count = _project.Editor.ActiveSurface.Elements.OfType<TextElement>().Count(e => e.BoundField is not null);
        DesignElement element = column.Contains("photo", StringComparison.OrdinalIgnoreCase)
            ? new ImageElement { Name = column, BoundField = column, X = 4, Y = size.HeightMm * 0.3, Width = 20, Height = 25 }
            : new TextElement { Name = column, BoundField = column, Text = column, X = size.WidthMm * (count / 7 % 2 == 0 ? 0.3 : 0.65), Y = 4 + count % 7 * 6.5, Width = size.WidthMm * 0.33, Height = 6 };
        _project.Editor.Add(element);
        return true;
    }

    /// <summary>
    /// Run after the user imports a file: finds a "Photos" folder beside it when the sheet holds bare file names, and,
    /// if the design has no data fields yet, puts every column on the card. An existing field layout is left alone.
    /// </summary>
    public void AutoSetup()
    {
        if (Table is not { } table || SourcePath is not { } source) return;

        var photo = Columns.ToList().FindIndex(c => c.Contains("photo", StringComparison.OrdinalIgnoreCase));
        if (_imageFolder is null && photo >= 0 && Path.GetDirectoryName(source) is { } folder
            && table.Rows.All(r => r[photo].IndexOfAny(new[] { '/', '\\' }) < 0))
        {
            var photos = Path.Combine(folder, "Photos");
            if (Directory.Exists(photos)) SetImageFolder(photos);
        }

        if (GetPlan().Entries.Count > 0) return;
        foreach (var column in Columns.ToList()) AddColumnToCard(column);
    }

    // ---------- record navigation and preview ----------

    public void SelectRecord(int index)
    {
        if (Table is null || Table.Rows.Count == 0) return;
        var clamped = Math.Clamp(index, 0, Table.Rows.Count - 1);
        if (clamped == CurrentIndex) return;
        CurrentIndex = clamped;
        Touch();
    }

    public void Next() => SelectRecord(CurrentIndex + 1);
    public void Previous() => SelectRecord(CurrentIndex - 1);

    /// <summary>The current record bound into the open design. The design in the editor is not touched.</summary>
    public RecordPreview GetPreview() => RecordPreviewBuilder.Build(_project.Editor.Design, GetPlan(), Table, CurrentIndex, EffectiveImageFolder);

    public BulkRequest CreateBulkRequest(IReadOnlyList<int> recordIndices, bool skipRecordsWithErrors)
    {
        if (Table is null) throw new DataSourceException("Open a data file first.");
        return new BulkRequest(_project.Editor.Design, GetPlan().Mapping, Table, recordIndices, EffectiveImageFolder, skipRecordsWithErrors);
    }

    /// <summary>Text for a record's file name taken from a column (null when the column is unknown or the record does not exist).</summary>
    public string? ValueAt(int recordIndex, string? column)
    {
        if (Table is null || string.IsNullOrWhiteSpace(column) || recordIndex < 0 || recordIndex >= Table.Rows.Count) return null;
        for (var i = 0; i < Table.Columns.Count; i++)
            if (string.Equals(Table.Columns[i], column, StringComparison.OrdinalIgnoreCase))
            {
                var row = Table.Rows[recordIndex];
                return i < row.Length ? row[i] : null;
            }
        return null;
    }

    // ---------- project integration ----------

    private DataSourceSettings? ToSettings() => string.IsNullOrWhiteSpace(SourcePath)
        ? null
        : new DataSourceSettings
        {
            FilePath = SourcePath,
            SheetIndex = _sheetIndex,
            SheetName = _sheetName,
            ImageFolder = _imageFolder,
            Mapping = new Dictionary<string, string>(_explicitMapping.Map)
        };

    private void Persist()
    {
        if (!_restoring) _project.SetDataSource(ToSettings());
        Touch();
    }

    private void Touch()
    {
        Version++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RestoreFromProject()
    {
        Interlocked.Increment(ref _loadGeneration);
        var settings = _project.DataSource;
        _restoring = true;
        try
        {
            Table = null; Sheets = Array.Empty<SheetInfo>(); CurrentIndex = 0; LoadProblem = null; SourceMissing = false;
            if (settings is null)
            {
                SourcePath = null; _sheetIndex = 0; _sheetName = null; _imageFolder = null; _explicitMapping = new();
                LastLoad = Task.CompletedTask;
                Touch();
                return;
            }

            SourcePath = settings.FilePath;
            _sheetIndex = settings.SheetIndex;
            _sheetName = settings.SheetName;
            _imageFolder = settings.ImageFolder;
            _explicitMapping = new ColumnMapping(settings.Mapping);

            var resolved = DataSourceResolver.Resolve(settings, _project.FilePath);
            if (resolved is null)
            {
                SourceMissing = true;
                LoadProblem = string.IsNullOrWhiteSpace(settings.FilePath)
                    ? "The project's data file is not set."
                    : $"The project's data file was not found: {settings.FilePath}. Choose it again with \"Choose file...\".";
                LastLoad = Task.CompletedTask;
                Touch();
                return;
            }
            SourcePath = resolved;
            Touch();
            LastLoad = RestoreLoadAsync(resolved, settings);
        }
        finally { _restoring = false; }
    }

    private async Task RestoreLoadAsync(string path, DataSourceSettings settings)
    {
        var generation = Volatile.Read(ref _loadGeneration);
        try
        {
            var loaded = await DataSourceLoader.LoadAsync(path, settings.SheetIndex, settings.SheetName).ConfigureAwait(true);
            if (generation != Volatile.Read(ref _loadGeneration)) return;
            _restoring = true;
            try { ApplyLoaded(loaded, resetPosition: true); }
            finally { _restoring = false; }
        }
        catch (DataSourceException ex)
        {
            if (generation != Volatile.Read(ref _loadGeneration)) return;
            LoadProblem = ex.Message;
            Touch();
        }
    }
}
