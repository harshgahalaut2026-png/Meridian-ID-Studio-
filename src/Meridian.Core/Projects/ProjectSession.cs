using Meridian.Core.Design;

namespace Meridian.Core.Projects;

/// <summary>
/// The currently open project: owns the editor, remembers the file, tracks unsaved changes and coordinates
/// save / open / autosave / crash recovery. UI-independent so it can be unit tested.
/// </summary>
public sealed class ProjectSession
{
    public const string DefaultName = "Untitled card";

    private readonly AutosaveManager _autosave;
    private readonly RecentProjectsStore _recent;
    private readonly string _assetCacheDirectory;
    private readonly string? _appVersion;
    private readonly string _sessionId = AutosaveManager.NewSessionId();
    private CardDesign _savedDesign;
    private DataSourceSettings? _savedDataSource;
    private OutputSettings? _savedOutput;
    private DateTime _createdUtc = DateTime.UtcNow;

    public ProjectSession(DesignEditor editor, AutosaveManager autosave, RecentProjectsStore recent, string assetCacheDirectory, string? appVersion = null)
    {
        Editor = editor;
        _autosave = autosave;
        _recent = recent;
        _assetCacheDirectory = assetCacheDirectory;
        _appVersion = appVersion;
        _savedDesign = editor.Design;
    }

    public DesignEditor Editor { get; }
    public string Name { get; private set; } = DefaultName;
    /// <summary>Full path of the .meridian file, or null for a project that has never been saved.</summary>
    public string? FilePath { get; private set; }
    public string SessionId => _sessionId;

    /// <summary>True when the design differs from what was last saved/opened. Undoing back to the saved state makes it clean again.</summary>
    public bool IsDirty => !Equals(Editor.Design, _savedDesign) || !Equals(DataSource, _savedDataSource) || !Equals(Output, _savedOutput);

    /// <summary>Spreadsheet reference and field mapping of the open project (null when the project has no data source).</summary>
    public DataSourceSettings? DataSource { get; private set; }

    /// <summary>Export and print choices of the open project (null until the user changes them).</summary>
    public OutputSettings? Output { get; private set; }

    /// <summary>Raised when <see cref="Output"/> changes through <see cref="SetOutput"/>.</summary>
    public event EventHandler? OutputChanged;

    /// <summary>Records new export/print choices. The project counts as changed until it is saved.</summary>
    public void SetOutput(OutputSettings? settings)
    {
        if (Equals(Output, settings)) return;
        Output = settings;
        OutputChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when <see cref="DataSource"/> changes through <see cref="SetDataSource"/>.</summary>
    public event EventHandler? DataSourceChanged;

    /// <summary>Raised after the open project was replaced (new, open, recover) so data services can reload their state.</summary>
    public event EventHandler? ProjectReplaced;

    /// <summary>Records a new data-source reference. The project counts as changed until it is saved.</summary>
    public void SetDataSource(DataSourceSettings? settings)
    {
        if (Equals(DataSource, settings)) return;
        DataSource = settings;
        DataSourceChanged?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<RecentProject> Recent => _recent.GetAll();

    public void NewProject(CardSize? size = null)
    {
        Editor.Load(CardDesign.Create(size ?? CardSize.Cr80));
        Name = DefaultName;
        FilePath = null;
        _createdUtc = DateTime.UtcNow;
        _savedDesign = Editor.Design;
        DataSource = null;
        _savedDataSource = null;
        Output = null;
        _savedOutput = null;
        _autosave.Discard(_sessionId);
        ProjectReplaced?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Opens a project. Throws <see cref="ProjectFormatException"/> for unusable files; the current project is left untouched in that case.</summary>
    public LoadResult Open(string path)
    {
        var full = Path.GetFullPath(path);
        var result = ProjectFile.Load(full, _assetCacheDirectory);
        Editor.Load(result.Project.Design);
        Name = string.IsNullOrWhiteSpace(result.Project.Name) ? Path.GetFileNameWithoutExtension(full) : result.Project.Name;
        FilePath = full;
        _createdUtc = result.Project.CreatedUtc;
        _savedDesign = Editor.Design;
        DataSource = result.Project.DataSource;
        _savedDataSource = DataSource;
        Output = result.Project.Output;
        _savedOutput = Output;
        _recent.Add(full, Name);
        _autosave.Discard(_sessionId);
        ProjectReplaced?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public SaveResult Save()
    {
        if (FilePath is null) throw new InvalidOperationException("The project has not been saved yet. Use Save As.");
        return SaveAs(FilePath);
    }

    /// <summary>Saves to a path (".meridian" is appended when missing). The project is named after the file.</summary>
    public SaveResult SaveAs(string path)
    {
        var full = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(full), ProjectFormat.Extension, StringComparison.OrdinalIgnoreCase))
            full += ProjectFormat.Extension;

        var design = Editor.Design;   // snapshot: edits made while saving stay "unsaved"
        var dataSource = DataSource;
        var output = Output;
        var name = Path.GetFileNameWithoutExtension(full);
        var stored = dataSource is null ? null : DataSourceResolver.WithRelativePath(dataSource, full);
        var result = ProjectFile.Save(Build(design, name, stored, output), full);

        FilePath = full;
        Name = name;
        _savedDesign = design;
        _savedDataSource = dataSource;
        _savedOutput = output;
        _recent.Add(full, name);
        _autosave.Discard(_sessionId);
        return result;
    }

    /// <summary>Writes a recovery snapshot when there are unsaved changes (and removes a stale one when there are none).</summary>
    public bool AutosaveIfDirty()
    {
        if (!IsDirty)
        {
            _autosave.Discard(_sessionId);
            return false;
        }
        _autosave.WriteSnapshot(_sessionId, Build(Editor.Design, Name, DataSource, Output), FilePath);
        return true;
    }

    /// <summary>Snapshots left behind by earlier sessions that did not end cleanly (newest first).</summary>
    public IReadOnlyList<RecoverableProject> FindRecoverable() =>
        _autosave.FindRecoverable().Where(r => r.SessionId != _sessionId).ToList();

    /// <summary>Loads a snapshot as the current project. It counts as unsaved until the user saves it.</summary>
    public LoadResult Recover(RecoverableProject snapshot)
    {
        var result = _autosave.Restore(snapshot, _assetCacheDirectory);
        Editor.Load(result.Project.Design);
        Name = string.IsNullOrWhiteSpace(result.Project.Name) ? DefaultName : result.Project.Name;
        FilePath = snapshot.OriginalPath;
        _createdUtc = result.Project.CreatedUtc;
        _savedDesign = new CardDesign { Size = new CardSize(0, 0) };   // sentinel: never equals a real design, so IsDirty is true
        DataSource = result.Project.DataSource;
        _savedDataSource = DataSource;
        Output = result.Project.Output;
        _savedOutput = Output;
        _autosave.Discard(snapshot.SessionId);
        AutosaveIfDirty();   // protect the recovered work immediately under this session
        ProjectReplaced?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public void DiscardRecoverable(RecoverableProject snapshot) => _autosave.Discard(snapshot.SessionId);

    /// <summary>Call on a clean shutdown so the next start does not offer recovery.</summary>
    public void EndSession() => _autosave.Discard(_sessionId);

    private MeridianProject Build(CardDesign design, string name, DataSourceSettings? dataSource, OutputSettings? output) => new()
    {
        Name = name,
        DataSource = dataSource,
        Output = output,
        CreatedUtc = _createdUtc,
        ModifiedUtc = DateTime.UtcNow,
        CreatedWith = _appVersion is null ? null : "Meridian " + _appVersion,
        Design = design
    };
}
