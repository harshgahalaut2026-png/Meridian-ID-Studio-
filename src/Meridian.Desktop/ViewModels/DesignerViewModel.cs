using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Cardholders;
using Meridian.Core.Design;
using Meridian.Core.Projects;
using Meridian.Core.Records;
using Meridian.Desktop.Helpers;
using Meridian.Desktop.Services;

namespace Meridian.Desktop.ViewModels;

public sealed record CardPresetItem(string Name, CardSize Size);

public sealed record LayerItem(Guid Id, string Title, string Glyph, bool Locked, bool Visible);

/// <summary>
/// View model of the card designer. It owns the <see cref="DesignEditor"/> (kept alive while the user visits other pages)
/// and exposes commands, the inspector properties of the single selected object, and the layers list.
/// </summary>
public sealed partial class DesignerViewModel : ViewModelBase
{
    public const double CanvasMarginPx = 40;
    private const double MinZoom = 0.25, MaxZoom = 8;

    private readonly IDialogService _dialogs;
    private readonly ProjectSession _session;
    private readonly IProjectPrompts _prompts;
    private readonly CardDataSession _data;
    private bool _previewWithData;
    private (CardDesign Design, int Version, CardSide Side, DesignSurface Surface)? _boundCache;
    private bool _recoveryChecked;
    private double _zoom = 1.0;
    private bool _showGrid = true;
    private bool _snapEnabled = true;
    private double _gridMm = 5;
    private double _viewportW, _viewportH;
    private bool _autoFitted;
    private bool _layerSelectionInProgress;
    private LayerItem? _selectedLayer;
    private double _customWidthMm, _customHeightMm;
    private readonly TemplateStore _templates;
    private readonly CardholderLibrary _library;
    private LengthUnit _sizeUnit = LengthUnit.Millimetre;
    private int _sizePixelDpi = 300;
    private bool _showRulers = true;

    public DesignerViewModel(IBarcodeService barcodes, IDialogService dialogs, ProjectSession session, IProjectPrompts prompts, CardDataSession data, TemplateStore templates, CardholderLibrary library)
    {
        _library = library;
        _library.FieldsChanged += (_, _) => OnPropertyChanged(nameof(AvailableColumns));
        Barcodes = barcodes;
        _templates = templates;
        _data = data;
        _dialogs = dialogs;
        _session = session;
        _prompts = prompts;
        Editor = session.Editor;
        Presets = CardSize.Presets.Select(p => new CardPresetItem(p.Name, p.Size)).ToList();
        FontFamilies = System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(n => n).ToList();
        Editor.Changed += (_, _) => OnEditorChanged();
        _data.Changed += (_, _) => OnDataChanged();
        _session.DataSourceChanged += (_, _) => OnPropertyChanged(string.Empty);   // the project title shows "*" for data-source changes too
        SyncCustomSize();
        RefreshTemplates();
        RebuildLayers();
        UpdateOverflow();

        AddTextCommand = new RelayCommand(AddText);
        AddRectangleCommand = new RelayCommand(() => AddShape(ShapeKind.Rectangle, 30, 18, "Rectangle"));
        AddEllipseCommand = new RelayCommand(() => AddShape(ShapeKind.Ellipse, 24, 24, "Ellipse"));
        AddLineCommand = new RelayCommand(() => AddShape(ShapeKind.Line, 40, 1, "Line"));
        AddBarcodeCommand = new RelayCommand(() => AddBarcode(BarcodeSymbology.Code128, 45, 16, "Barcode"));
        AddQrCommand = new RelayCommand(() => AddBarcode(BarcodeSymbology.Qr, 20, 20, "QR code"));
        AddImageCommand = new RelayCommand(AddImage);

        RefreshRecent();
        var autosaveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        autosaveTimer.Tick += (_, _) => AutosaveTick();
        autosaveTimer.Start();
    }

    public DesignEditor Editor { get; }
    public IBarcodeService Barcodes { get; }
    public IReadOnlyList<CardPresetItem> Presets { get; }
    public IReadOnlyList<string> FontFamilies { get; }
    public ObservableCollection<LayerItem> Layers { get; } = new();
    public HashSet<Guid> OverflowIds { get; private set; } = new();

    public Array Symbologies { get; } = Enum.GetValues(typeof(BarcodeSymbology));
    public Array ErrorCorrections { get; } = Enum.GetValues(typeof(QrErrorCorrection));
    public Array HAligns { get; } = Enum.GetValues(typeof(HorizontalAlign));
    public Array VAligns { get; } = Enum.GetValues(typeof(VerticalAlign));
    public Array ShapeTypes { get; } = Enum.GetValues(typeof(ShapeKind));
    public Array ImageFits { get; } = Enum.GetValues(typeof(ImageFit));

    /// <summary>Raised when the canvas must repaint. The argument is true when the canvas size may have changed.</summary>
    public event Action<bool>? RedrawRequested;

    // ---------- commands that need no parameter wiring in code-behind ----------
    public IRelayCommand AddTextCommand { get; }
    public IRelayCommand AddRectangleCommand { get; }
    public IRelayCommand AddEllipseCommand { get; }
    public IRelayCommand AddLineCommand { get; }
    public IRelayCommand AddBarcodeCommand { get; }
    public IRelayCommand AddQrCommand { get; }
    public IRelayCommand AddImageCommand { get; }

    // ---------- project: new / open / save / recent / recovery ----------
    public ObservableCollection<RecentProject> RecentProjects { get; } = new();
    public bool HasRecent => RecentProjects.Count > 0;
    public string ProjectTitle => _session.IsDirty ? _session.Name + " *" : _session.Name;
    public string ProjectPath => _session.FilePath ?? "Not saved yet";
    public bool IsDirty => _session.IsDirty;

    /// <summary>Bound to the "Recent" drop-down: choosing an entry opens it, then the box resets.</summary>
    public RecentProject? SelectedRecent
    {
        get => null;
        set
        {
            if (value is not null && ConfirmDiscardChanges()) OpenPath(value.Path);
            OnPropertyChanged();
        }
    }

    private void RefreshRecent()
    {
        RecentProjects.Clear();
        foreach (var r in _session.Recent) RecentProjects.Add(r);
        OnPropertyChanged(nameof(HasRecent));
    }

    /// <summary>Asks about unsaved changes. Returns false when the user cancels (or a requested save fails).</summary>
    private bool ConfirmDiscardChanges()
    {
        if (!_session.IsDirty) return true;
        return _prompts.AskSaveChanges(_session.Name) switch
        {
            SavePromptResult.Save => SaveInteractive(),
            SavePromptResult.Discard => true,
            _ => false
        };
    }

    private bool SaveInteractive()
    {
        var path = _session.FilePath ?? _prompts.PickProjectToSave(_session.Name);
        return path is not null && DoSave(path);
    }

    private bool DoSave(string path)
    {
        try
        {
            var result = _session.SaveAs(path);
            ErrorMessage = null;
            StatusMessage = result.MissingAssets.Count > 0
                ? $"Saved. {result.MissingAssets.Count} image file(s) were not found and could not be embedded."
                : "Saved.";
            RefreshRecent();
            OnPropertyChanged(string.Empty);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ProjectFormatException)
        {
            ErrorMessage = "Could not save the project: " + ex.Message;
            return false;
        }
    }

    private void OpenPath(string path)
    {
        try
        {
            ReportLoad(_session.Open(path), "Project opened with notes");
            ErrorMessage = null;
            StatusMessage = $"Opened {_session.Name}.";
            FitToScreenCommand.Execute(null);
        }
        catch (Exception ex) when (ex is ProjectFormatException or IOException or UnauthorizedAccessException)
        {
            ErrorMessage = $"Could not open the project: {ex.Message}";
        }
        RefreshRecent();
        OnPropertyChanged(string.Empty);
    }

    private void ReportLoad(LoadResult result, string title)
    {
        var lines = result.Warnings
            .Concat(result.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Message))
            .Concat(result.Issues.Where(i => i.Severity == IssueSeverity.Warning).Select(i => i.Message))
            .ToList();
        _prompts.ShowWarnings(title, lines);
    }

    [RelayCommand]
    private void NewProject()
    {
        if (!ConfirmDiscardChanges()) return;
        _session.NewProject();
        ErrorMessage = null;
        StatusMessage = "New project.";
        RefreshRecent();
        OnPropertyChanged(string.Empty);
        FitToScreenCommand.Execute(null);
    }

    [RelayCommand]
    private void OpenProject()
    {
        if (!ConfirmDiscardChanges()) return;
        var path = _prompts.PickProjectToOpen();
        if (path is not null) OpenPath(path);
    }

    [RelayCommand]
    private void Save()
    {
        if (_session.FilePath is null) SaveAs();
        else DoSave(_session.FilePath);
    }

    [RelayCommand]
    private void SaveAs()
    {
        var path = _prompts.PickProjectToSave(_session.Name);
        if (path is not null) DoSave(path);
    }

    private void AutosaveTick()
    {
        try { _session.AutosaveIfDirty(); }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Autosave failed"); }
    }

    /// <summary>Called before the app closes or signs out. False keeps the app open.</summary>
    public bool ConfirmLeave()
    {
        Meridian.Desktop.Helpers.FocusCommit.CommitFocusedText();
        if (!ConfirmDiscardChanges()) return false;
        _session.EndSession();   // clean exit: no recovery prompt next time
        return true;
    }

    private async Task LoadCardholderFieldsAsync()
    {
        try { await _library.ReloadFieldsAsync(); }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Could not read the cardholder fields"); }
    }

    public string TextFallback { get => (SelectedElement as TextElement)?.FallbackText ?? string.Empty; set => ApplyText(t => t with { FallbackText = string.IsNullOrEmpty(value) ? null : value }); }
    public bool KeepImageWhenEmpty { get => (SelectedElement as ImageElement)?.KeepImageWhenEmpty ?? false; set => ApplyImage(i => i with { KeepImageWhenEmpty = value }); }

    /// <summary>On the first visit, offers to recover work from a session that did not close cleanly.</summary>
    public override Task InitializeAsync()
    {
        _ = LoadCardholderFieldsAsync();
        if (_recoveryChecked) return Task.CompletedTask;
        _recoveryChecked = true;

        var found = _session.FindRecoverable();
        if (found.Count > 0)
        {
            try
            {
                if (_prompts.AskRecover(found[0]))
                {
                    ReportLoad(_session.Recover(found[0]), "Recovered project");
                    StatusMessage = "Recovered unsaved work. Save it to keep it.";
                    foreach (var older in found.Skip(1)) _session.DiscardRecoverable(older);
                    FitToScreenCommand.Execute(null);
                }
                else
                {
                    foreach (var snapshot in found) _session.DiscardRecoverable(snapshot);
                }
            }
            catch (Exception ex) when (ex is ProjectFormatException or IOException or UnauthorizedAccessException)
            {
                ErrorMessage = "The recovery copy could not be opened: " + ex.Message;
                foreach (var snapshot in found) _session.DiscardRecoverable(snapshot);
            }
        }
        RefreshRecent();
        OnPropertyChanged(string.Empty);
        return Task.CompletedTask;
    }

    // ---------- view state ----------
    public double Zoom => _zoom;
    public string ZoomText => $"{_zoom:P0}";

    public bool ShowGrid
    {
        get => _showGrid;
        set { if (SetProperty(ref _showGrid, value)) RedrawRequested?.Invoke(false); }
    }

    public bool SnapEnabled
    {
        get => _snapEnabled;
        set => SetProperty(ref _snapEnabled, value);
    }

    public double GridMm
    {
        get => _gridMm;
        set
        {
            if (value < 0.5 || value > 50) { ErrorMessage = "Grid spacing must be between 0.5 and 50 mm."; OnPropertyChanged(); return; }
            ErrorMessage = null;
            if (SetProperty(ref _gridMm, value)) RedrawRequested?.Invoke(false);
        }
    }

    public void ZoomTo(double zoom)
    {
        var clamped = Math.Clamp(zoom, MinZoom, MaxZoom);
        if (Math.Abs(clamped - _zoom) < 1e-9) return;
        _zoom = clamped;
        OnPropertyChanged(nameof(Zoom));
        OnPropertyChanged(nameof(ZoomText));
        RedrawRequested?.Invoke(true);
    }

    public void ZoomBy(double factor) => ZoomTo(_zoom * factor);

    public void SetViewport(double width, double height)
    {
        _viewportW = width;
        _viewportH = height;
    }

    public void EnsureInitialFit()
    {
        if (_autoFitted || _viewportW < 50) return;
        _autoFitted = true;
        FitToScreen();
    }

    [RelayCommand] private void ZoomIn() => ZoomBy(1.25);
    [RelayCommand] private void ZoomOut() => ZoomBy(0.8);
    [RelayCommand] private void ZoomReset() => ZoomTo(1.0);

    [RelayCommand]
    private void FitToScreen()
    {
        if (_viewportW < 50 || _viewportH < 50) return;
        var size = Editor.Design.Size;
        var pxW = size.WidthMm * 96.0 / 25.4;
        var pxH = size.HeightMm * 96.0 / 25.4;
        var availW = Math.Max(100, _viewportW - 2 * CanvasMarginPx - 24);
        var availH = Math.Max(100, _viewportH - 2 * CanvasMarginPx - 24);
        ZoomTo(Math.Min(availW / pxW, availH / pxH));
    }

    // ---------- editor state exposed to the UI ----------
    public bool CanUndo => Editor.CanUndo;
    public bool CanRedo => Editor.CanRedo;

    public bool IsFrontActive
    {
        get => Editor.ActiveSide == CardSide.Front;
        set { if (value) Editor.SwitchSide(CardSide.Front); }
    }

    public bool IsBackActive
    {
        get => Editor.ActiveSide == CardSide.Back;
        set { if (value) Editor.SwitchSide(CardSide.Back); }
    }

    public bool IsPortrait
    {
        get => Editor.Design.Size.Orientation == CardOrientation.Portrait;
        set
        {
            if (value == IsPortrait) return;
            Editor.SetOrientation(value ? CardOrientation.Portrait : CardOrientation.Landscape);
        }
    }

    public CardPresetItem? SelectedPreset
    {
        get
        {
            var s = Editor.Design.Size;
            return Presets.FirstOrDefault(p =>
                (Math.Abs(p.Size.WidthMm - s.WidthMm) < 0.01 && Math.Abs(p.Size.HeightMm - s.HeightMm) < 0.01) ||
                (Math.Abs(p.Size.WidthMm - s.HeightMm) < 0.01 && Math.Abs(p.Size.HeightMm - s.WidthMm) < 0.01));
        }
        set
        {
            if (value is null || value == SelectedPreset) return;
            Editor.SetCardSize(value.Size.WithOrientation(Editor.Design.Size.Orientation));
        }
    }

    public double CustomWidthMm { get => _customWidthMm; set => SetProperty(ref _customWidthMm, value); }
    public double CustomHeightMm { get => _customHeightMm; set => SetProperty(ref _customHeightMm, value); }

    // custom size can be typed in millimetres, inches or pixels (pixels at a chosen resolution); the design always stores millimetres
    public Array SizeUnits { get; } = Enum.GetValues(typeof(LengthUnit));
    public IReadOnlyList<int> PixelDpis { get; } = new[] { 72, 96, 150, 300, 600 };

    public LengthUnit SizeUnit
    {
        get => _sizeUnit;
        set
        {
            if (!SetProperty(ref _sizeUnit, value)) return;
            OnPropertyChanged(nameof(CustomWidth)); OnPropertyChanged(nameof(CustomHeight));
            OnPropertyChanged(nameof(IsPixelUnit)); OnPropertyChanged(nameof(SizeUnitHint));
        }
    }

    public int SizePixelDpi
    {
        get => _sizePixelDpi;
        set
        {
            if (!SetProperty(ref _sizePixelDpi, value)) return;
            OnPropertyChanged(nameof(CustomWidth)); OnPropertyChanged(nameof(CustomHeight));
        }
    }

    public bool IsPixelUnit => _sizeUnit == LengthUnit.Pixel;
    public string SizeUnitHint => $"Width and height in {LengthUnits.Label(_sizeUnit)}" + (IsPixelUnit ? $" at {_sizePixelDpi} dpi" : string.Empty);

    public double CustomWidth
    {
        get => Math.Round(LengthUnits.FromMm(_customWidthMm, _sizeUnit, _sizePixelDpi), 2);
        set { CustomWidthMm = LengthUnits.ToMm(value, _sizeUnit, _sizePixelDpi); OnPropertyChanged(); }
    }

    public double CustomHeight
    {
        get => Math.Round(LengthUnits.FromMm(_customHeightMm, _sizeUnit, _sizePixelDpi), 2);
        set { CustomHeightMm = LengthUnits.ToMm(value, _sizeUnit, _sizePixelDpi); OnPropertyChanged(); }
    }

    public bool ShowRulers
    {
        get => _showRulers;
        set { if (SetProperty(ref _showRulers, value)) RedrawRequested?.Invoke(false); }
    }

    // ---------- templates ----------
    public ObservableCollection<string> TemplateNames { get; } = new();
    [ObservableProperty] private string? _selectedTemplate;
    [ObservableProperty] private string _newTemplateName = string.Empty;

    public void RefreshTemplates()
    {
        var names = _templates.List();
        TemplateNames.Clear();
        foreach (var n in names) TemplateNames.Add(n);
    }

    [RelayCommand]
    private void SaveTemplate()
    {
        try
        {
            var name = NewTemplateName.Trim();
            var overwrite = false;
            if (_templates.Exists(name))
            {
                if (!_dialogs.Confirm("Replace template", $"A template named '{name}' already exists. Replace it?")) return;
                overwrite = true;
            }
            _templates.Save(name, Editor.Design, overwrite);
            RefreshTemplates();
            SelectedTemplate = TemplateNames.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) ?? SelectedTemplate;
            NewTemplateName = string.Empty;
            ErrorMessage = null;
            StatusMessage = $"Template '{name}' saved.";
        }
        catch (TemplateException ex) { ErrorMessage = ex.Message; }
    }

    [RelayCommand]
    private void ApplyTemplate()
    {
        if (string.IsNullOrWhiteSpace(SelectedTemplate)) { ErrorMessage = "Choose a template first."; return; }
        try
        {
            var design = _templates.Load(SelectedTemplate);
            if (_session.IsDirty && !_dialogs.Confirm("Apply template", "Applying a template replaces the design you are working on. Continue?")) return;
            Editor.Load(design);
            ErrorMessage = null;
            StatusMessage = $"Template '{SelectedTemplate}' applied. Use Save to keep your project.";
        }
        catch (TemplateException ex) { ErrorMessage = ex.Message; }
    }

    [RelayCommand]
    private void DeleteTemplate()
    {
        if (string.IsNullOrWhiteSpace(SelectedTemplate)) { ErrorMessage = "Choose a template first."; return; }
        if (!_dialogs.Confirm("Delete template", $"Delete the template '{SelectedTemplate}'? This cannot be undone.")) return;
        try
        {
            _templates.Delete(SelectedTemplate);
            RefreshTemplates();
            SelectedTemplate = null;
            StatusMessage = "Template deleted.";
        }
        catch (TemplateException ex) { ErrorMessage = ex.Message; }
    }

    [RelayCommand]
    private void ApplyCustomSize()
    {
        if (!CardSize.TryCreate(CustomWidthMm, CustomHeightMm, out var size))
        {
            ErrorMessage = $"Card size must be between {LengthUnits.FromMm(CardSize.MinMm, _sizeUnit, _sizePixelDpi):0.##} and {LengthUnits.FromMm(CardSize.MaxMm, _sizeUnit, _sizePixelDpi):0.##} {LengthUnits.Label(_sizeUnit)}.";
            return;
        }
        ErrorMessage = null;
        Editor.SetCardSize(size);
    }

    public string BackgroundColor
    {
        get => Editor.ActiveSurface.BackgroundColorHex;
        set
        {
            if (!ColorHex.IsValid(value)) { ErrorMessage = "Colour must look like #RRGGBB."; OnPropertyChanged(); return; }
            ErrorMessage = null;
            Editor.SetBackgroundColor(value);
        }
    }

    public int OverflowCount => OverflowIds.Count;
    private string _textNotes = string.Empty;
    public string OverflowText => (OverflowIds.Count == 0 ? "All objects are inside the card."
        : $"{OverflowIds.Count} object(s) extend beyond the card edge (shown in red).") + _textNotes;

    // ---------- spreadsheet data ----------
    /// <summary>Cardholder fields and spreadsheet columns, offered when binding objects to fields.</summary>
    public IReadOnlyList<string> AvailableColumns =>
        _library.Fields.Select(f => f.Name).Concat(_data.Columns).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    public bool HasData => _data.HasData && _data.RecordCount > 0;
    public string DataRecordText => HasData ? $"{_data.CurrentIndex + 1:N0} / {_data.RecordCount:N0}" : "no data";

    /// <summary>Shows the canvas with the current record's values filled in. The design itself is never changed by this.</summary>
    public bool PreviewWithData
    {
        get => _previewWithData;
        set { if (SetProperty(ref _previewWithData, value)) RedrawRequested?.Invoke(false); }
    }

    /// <summary>What the canvas draws: the editable surface, or a copy with the current record bound in when "show record" is on.</summary>
    public DesignSurface DisplaySurface
    {
        get
        {
            var active = Editor.ActiveSurface;
            if (!_previewWithData || !HasData) return active;
            var design = Editor.Design;
            if (_boundCache is { } c && ReferenceEquals(c.Design, design) && c.Version == _data.Version && c.Side == Editor.ActiveSide) return c.Surface;
            var surface = _data.GetPreview().Card?.Design.GetSurface(Editor.ActiveSide) ?? active;
            _boundCache = (design, _data.Version, Editor.ActiveSide, surface);
            return surface;
        }
    }

    private void OnDataChanged()
    {
        OnPropertyChanged(string.Empty);
        RedrawRequested?.Invoke(false);
    }

    [RelayCommand] private void PreviewPreviousRecord() => _data.Previous();
    [RelayCommand] private void PreviewNextRecord() => _data.Next();

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Data field feeding the selected text object (its text is then replaced by the record's value).</summary>
    public string TextBoundField { get => (SelectedElement as TextElement)?.BoundField ?? string.Empty; set => ApplyText(t => t with { BoundField = NullIfBlank(value) }); }
    public string BarcodeBoundField { get => (SelectedElement as BarcodeElement)?.BoundField ?? string.Empty; set => ApplyBarcode(b => b with { BoundField = NullIfBlank(value) }); }
    public string ImageBoundField { get => (SelectedElement as ImageElement)?.BoundField ?? string.Empty; set => ApplyImage(i => i with { BoundField = NullIfBlank(value) }); }

    /// <summary>Bound to a drop-down of columns: choosing one appends its {{placeholder}} to the selected text, then the box resets.</summary>
    public string? InsertFieldChoice
    {
        get => null;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && SelectedElement is TextElement)
            {
                if (value.Contains('{') || value.Contains('}'))
                    StatusMessage = "A column name containing braces cannot be used as a placeholder.";
                else
                    ApplyText(t => t with { Text = t.Text + "{{" + value + "}}" });
            }
            OnPropertyChanged();
        }
    }

    /// <summary>Adds a new object bound to the chosen column: a picture frame for photo columns, otherwise text.</summary>
    public string? AddFieldChoice
    {
        get => null;
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                if (value.Contains("photo", StringComparison.OrdinalIgnoreCase))
                    Place(new ImageElement { Name = NextName(value), BoundField = value, Width = 20, Height = 25 });
                else
                    Place(new TextElement { Name = NextName(value), BoundField = value, Text = value, Width = 40, Height = 8 });
                if (HasData) PreviewWithData = true;
            }
            OnPropertyChanged();
        }
    }

    // ---------- selection ----------
    public int SelectionCount => Editor.Selection.Count;
    public bool HasSelection => Editor.Selection.Count > 0;

    public DesignElement? SelectedElement
    {
        get
        {
            if (Editor.Selection.Count != 1) return null;
            var id = Editor.Selection.First();
            return Editor.ActiveSurface.Elements.FirstOrDefault(e => e.Id == id);
        }
    }

    public bool IsSingle => SelectedElement is not null;
    public bool IsText => SelectedElement is TextElement;
    public bool IsShape => SelectedElement is ShapeElement;
    public bool IsBarcode => SelectedElement is BarcodeElement;
    public bool IsImage => SelectedElement is ImageElement;
    public bool IsMulti => Editor.Selection.Count > 1;
    public bool NothingSelected => Editor.Selection.Count == 0;
    public string SelectionText => Editor.Selection.Count switch
    {
        0 => "Nothing selected",
        1 => SelectedElement is { } e ? $"{LayerTitle(e)}{(e.Locked ? " (locked)" : "")}" : "1 object",
        var n => $"{n} objects selected"
    };

    public LayerItem? SelectedLayer
    {
        get => _selectedLayer;
        set
        {
            if (_layerSelectionInProgress) return;
            _selectedLayer = value;
            // Only change the selection when the clicked layer is not already selected; otherwise the list's
            // own refresh after every edit would collapse a multi-selection to a single object.
            if (value is not null && !Editor.Selection.Contains(value.Id))
            {
                _layerSelectionInProgress = true;
                try { Editor.Select(new[] { value.Id }); }
                finally { _layerSelectionInProgress = false; }
            }
            OnPropertyChanged();
        }
    }

    private List<Guid> Sel => Editor.Selection.ToList();

    private void OnEditorChanged()
    {
        if (!_layerSelectionInProgress) RebuildLayers();
        UpdateOverflow();
        SyncCustomSize();
        OnPropertyChanged(string.Empty);   // refresh every bound property
        RedrawRequested?.Invoke(true);
    }

    private void SyncCustomSize()
    {
        _customWidthMm = Math.Round(Editor.Design.Size.WidthMm, 2);
        _customHeightMm = Math.Round(Editor.Design.Size.HeightMm, 2);
        OnPropertyChanged(nameof(CustomWidth));
        OnPropertyChanged(nameof(CustomHeight));
    }

    private void UpdateOverflow()
    {
        OverflowIds = DesignAnalysis.FindOutsideCard(Editor.Design, Editor.ActiveSide).ToHashSet();
        var texts = Editor.ActiveSurface.Elements.OfType<TextElement>().Where(t => t.Visible).ToList();
        var tight = texts.Where(Meridian.Desktop.Rendering.TextPainter.Overflows).Select(LayerTitle).ToList();
        var unspaced = texts.Where(t => t.LetterSpacingPt != 0 && SpacedTextLayout.NeedsShaping(t.Text)).Select(LayerTitle).ToList();
        _textNotes = (tight.Count == 0 ? string.Empty : $"\nText is cut off: {string.Join(", ", tight)}")
                     + (unspaced.Count == 0 ? string.Empty : $"\nLetter spacing is not applied to joined scripts: {string.Join(", ", unspaced)}");
    }

    private void RebuildLayers()
    {
        Layers.Clear();
        foreach (var e in Editor.ActiveSurface.Elements.Reverse())
            Layers.Add(new LayerItem(e.Id, LayerTitle(e) + (e.GroupId is null ? string.Empty : "  [group]"), KindGlyph(e), e.Locked, e.Visible));
        _selectedLayer = Layers.FirstOrDefault(l => Editor.Selection.Contains(l.Id));
    }

    private static string LayerTitle(DesignElement e)
    {
        if (!string.IsNullOrWhiteSpace(e.Name)) return e.Name;
        return e switch
        {
            TextElement t => string.IsNullOrWhiteSpace(t.Text) ? "Text" : (t.Text.Length > 22 ? t.Text[..22] + "..." : t.Text),
            _ => e.Kind
        };
    }

    private static string KindGlyph(DesignElement e) => e switch
    {
        TextElement => "\uE8D2",
        ImageElement => "\uE91B",
        BarcodeElement => "\uE8EC",
        _ => "\uE7C9"
    };

    // ---------- adding objects ----------
    private string NextName(string prefix)
    {
        var count = Editor.Design.Front.Elements.Count + Editor.Design.Back.Elements.Count + 1;
        return $"{prefix} {count}";
    }

    private void Place(DesignElement element)
    {
        var size = Editor.Design.Size;
        var w = Math.Min(element.Width, size.WidthMm);
        var h = Math.Min(element.Height, size.HeightMm);
        Editor.Add(element with { Width = w, Height = h, X = (size.WidthMm - w) / 2, Y = (size.HeightMm - h) / 2 });
    }

    private void AddText() =>
        Place(new TextElement { Name = NextName("Text"), Text = "New text", Width = 40, Height = 8 });

    private void AddShape(ShapeKind kind, double w, double h, string name) =>
        Place(new ShapeElement
        {
            Name = NextName(name), Shape = kind, Width = w, Height = h,
            FillColorHex = kind == ShapeKind.Line ? null : "#DCE3FF",
            StrokeColorHex = "#2F3A8F", StrokeWidthMm = kind == ShapeKind.Line ? 0.5 : 0.3
        });

    private void AddBarcode(BarcodeSymbology symbology, double w, double h, string name) =>
        Place(new BarcodeElement
        {
            Name = NextName(name), Symbology = symbology, Width = w, Height = h,
            Content = symbology == BarcodeSymbology.Qr ? "https://example.com" : "123456789"
        });

    private void AddImage()
    {
        var path = _dialogs.PickOpenFile("Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif");
        if (path is null) return;
        try
        {
            var (wMm, hMm) = ImageSizeMm(path);
            Place(new ImageElement { Name = NextName("Image"), AssetPath = path, Width = wMm, Height = hMm });
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Cannot read this image: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ImportBackground()
    {
        var path = _dialogs.PickOpenFile("Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif");
        if (path is null) return;
        try
        {
            var (width, height) = SafeBitmap.OrientedSize(path);
            Editor.AddBackground(path, width, height);
            StatusMessage = "Background added and locked. Unlock it in the layer list to move or resize it.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Cannot use this image: {ex.Message}";
        }
    }

    private static (double W, double H) ImageSizeMm(string path)
    {
        var (width, height) = SafeBitmap.OrientedSize(path);
        double ratio = height == 0 ? 1 : (double)width / height;
        const double target = 30;
        return ratio >= 1 ? (target, target / ratio) : (target * ratio, target);
    }

    // ---------- edit commands ----------
    [RelayCommand] private void Undo() => Editor.Undo();
    [RelayCommand] private void Redo() => Editor.Redo();
    [RelayCommand] private void SelectAll() => Editor.SelectAll();
    [RelayCommand] private void Copy() => StatusMessage = Editor.Copy(Sel) == 0 ? null : "Copied.";
    [RelayCommand] private void Paste() => Editor.Paste();
    [RelayCommand] private void Duplicate() => Editor.Duplicate(Sel);
    [RelayCommand] private void CutSelected() { if (Editor.Copy(Sel) > 0) DeleteSelected(); }

    [RelayCommand]
    private void DeleteSelected()
    {
        var ids = Sel;
        if (ids.Count == 0) return;
        if (Editor.Remove(ids) == 0) StatusMessage = "Locked objects cannot be deleted. Unlock them first.";
    }

    [RelayCommand] private void CopyToOtherSide()
    {
        var n = Editor.CopyToOtherSide(Sel);
        StatusMessage = n == 0 ? null : $"Copied {n} object(s) to the {(Editor.ActiveSide == CardSide.Front ? "back" : "front")}.";
    }

    public void Nudge(double dxMm, double dyMm) => Editor.Move(Sel, dxMm, dyMm);

    // ---------- arrange ----------
    [RelayCommand] private void Group()
    {
        if (Editor.Group(Sel) is null) StatusMessage = "Select two or more unlocked objects to group them.";
    }
    [RelayCommand] private void Ungroup() => Editor.Ungroup(Sel);
    [RelayCommand] private void LockSelected() => Editor.SetLocked(Sel, true);
    [RelayCommand] private void UnlockSelected() => Editor.SetLocked(Sel, false);
    [RelayCommand] private void BringForward() => Editor.Reorder(Sel, ZOrderMove.BringForward);
    [RelayCommand] private void SendBackward() => Editor.Reorder(Sel, ZOrderMove.SendBackward);
    [RelayCommand] private void BringToFront() => Editor.Reorder(Sel, ZOrderMove.BringToFront);
    [RelayCommand] private void SendToBack() => Editor.Reorder(Sel, ZOrderMove.SendToBack);
    [RelayCommand] private void AlignLeft() => Editor.Align(Sel, AlignMode.Left);
    [RelayCommand] private void AlignCenter() => Editor.Align(Sel, AlignMode.CenterHorizontal);
    [RelayCommand] private void AlignRight() => Editor.Align(Sel, AlignMode.Right);
    [RelayCommand] private void AlignTop() => Editor.Align(Sel, AlignMode.Top);
    [RelayCommand] private void AlignMiddle() => Editor.Align(Sel, AlignMode.CenterVertical);
    [RelayCommand] private void AlignBottom() => Editor.Align(Sel, AlignMode.Bottom);

    [RelayCommand]
    private void DistributeHorizontally()
    {
        if (Editor.Distribute(Sel, true) == 0) StatusMessage = "Select three or more unlocked objects to distribute them.";
    }

    [RelayCommand]
    private void DistributeVertically()
    {
        if (Editor.Distribute(Sel, false) == 0) StatusMessage = "Select three or more unlocked objects to distribute them.";
    }

    [RelayCommand] private void ToggleLayerLock(Guid id)
    {
        var e = Editor.ActiveSurface.Elements.FirstOrDefault(x => x.Id == id);
        if (e is not null) Editor.SetLocked(new[] { id }, !e.Locked);
    }

    [RelayCommand] private void ToggleLayerVisible(Guid id)
    {
        var e = Editor.ActiveSurface.Elements.FirstOrDefault(x => x.Id == id);
        if (e is null) return;
        if (Editor.SetVisible(new[] { id }, !e.Visible) == 0) StatusMessage = "Unlock the object before hiding it.";
    }

    // ---------- inspector: geometry ----------
    private void Apply(Func<DesignElement, DesignElement> change)
    {
        if (SelectedElement is { } s && !Editor.Update(s.Id, change))
        {
            StatusMessage = s.Locked ? "This object is locked. Unlock it to edit its properties." : "That value is not a valid number.";
            OnPropertyChanged(string.Empty);
        }
    }

    private void ApplyText(Func<TextElement, TextElement> change) => Apply(e => e is TextElement t ? change(t) : e);
    private void ApplyShape(Func<ShapeElement, ShapeElement> change) => Apply(e => e is ShapeElement s ? change(s) : e);
    private void ApplyBarcode(Func<BarcodeElement, BarcodeElement> change) => Apply(e => e is BarcodeElement b ? change(b) : e);
    private void ApplyImage(Func<ImageElement, ImageElement> change) => Apply(e => e is ImageElement i ? change(i) : e);

    private void ApplyBounds(double x, double y, double w, double h)
    {
        if (SelectedElement is not { } s) return;
        if (!Editor.SetBounds(s.Id, x, y, w, h))
        {
            StatusMessage = s.Locked ? "This object is locked. Unlock it to move or resize it." : "That value is not a valid number.";
            OnPropertyChanged(string.Empty);
        }
    }

    private bool CheckColor(string value, string property, bool allowEmpty = false)
    {
        if ((allowEmpty && string.IsNullOrWhiteSpace(value)) || ColorHex.IsValid(value)) { ErrorMessage = null; return true; }
        ErrorMessage = "Colour must look like #RRGGBB (or #AARRGGBB).";
        OnPropertyChanged(property);
        return false;
    }

    public string ObjectName
    {
        get => SelectedElement?.Name ?? string.Empty;
        set => Apply(e => e with { Name = value ?? string.Empty });
    }

    public double PosX
    {
        get => SelectedElement?.X ?? 0;
        set { if (SelectedElement is { } e && Math.Abs(e.X - value) > 1e-6) ApplyBounds(value, e.Y, e.Width, e.Height); }
    }

    public double PosY
    {
        get => SelectedElement?.Y ?? 0;
        set { if (SelectedElement is { } e && Math.Abs(e.Y - value) > 1e-6) ApplyBounds(e.X, value, e.Width, e.Height); }
    }

    public double SizeW
    {
        get => SelectedElement?.Width ?? 0;
        set { if (SelectedElement is { } e && Math.Abs(e.Width - value) > 1e-6) ApplyBounds(e.X, e.Y, value, e.Height); }
    }

    public double SizeH
    {
        get => SelectedElement?.Height ?? 0;
        set { if (SelectedElement is { } e && Math.Abs(e.Height - value) > 1e-6) ApplyBounds(e.X, e.Y, e.Width, value); }
    }

    public double Rotation
    {
        get => SelectedElement?.RotationDeg ?? 0;
        set
        {
            if (SelectedElement is not { } e) return;
            if (Editor.SetRotation(new[] { e.Id }, value) == 0)
            {
                StatusMessage = e.Locked ? "This object is locked. Unlock it to rotate it." : "That value is not a valid number.";
                OnPropertyChanged(string.Empty);
            }
        }
    }

    /// <summary>Object opacity as a percentage (0 = invisible, 100 = opaque).</summary>
    public double OpacityPercent
    {
        get => Math.Round((SelectedElement?.Opacity ?? 1.0) * 100, 1);
        set => Apply(e => e with { Opacity = Math.Clamp(value, 0, 100) / 100.0 });
    }

    // ---------- inspector: text ----------
    public string TextValue { get => (SelectedElement as TextElement)?.Text ?? string.Empty; set => ApplyText(t => t with { Text = value ?? string.Empty }); }
    public string FontFamilyName { get => (SelectedElement as TextElement)?.FontFamily ?? string.Empty; set { if (!string.IsNullOrEmpty(value)) ApplyText(t => t with { FontFamily = value }); } }
    public double FontSizePt { get => (SelectedElement as TextElement)?.FontSizePt ?? 10; set => ApplyText(t => t with { FontSizePt = Math.Clamp(value, 1, 300) }); }
    public bool IsBold { get => (SelectedElement as TextElement)?.Bold ?? false; set => ApplyText(t => t with { Bold = value }); }
    public bool IsItalic { get => (SelectedElement as TextElement)?.Italic ?? false; set => ApplyText(t => t with { Italic = value }); }
    public bool IsUnderline { get => (SelectedElement as TextElement)?.Underline ?? false; set => ApplyText(t => t with { Underline = value }); }
    public bool IsShrinkToFit { get => (SelectedElement as TextElement)?.AutoSize ?? false; set => ApplyText(t => t with { AutoSize = value }); }
    public bool TextRich { get => (SelectedElement as TextElement)?.RichText ?? false; set => ApplyText(t => t with { RichText = value }); }
    public bool TextWrap { get => (SelectedElement as TextElement)?.Wrap ?? true; set => ApplyText(t => t with { Wrap = value }); }
    public bool TextMultiline { get => (SelectedElement as TextElement)?.Multiline ?? true; set => ApplyText(t => t with { Multiline = value }); }
    public HorizontalAlign TextHAlign { get => (SelectedElement as TextElement)?.HorizontalAlign ?? HorizontalAlign.Left; set => ApplyText(t => t with { HorizontalAlign = value }); }
    public VerticalAlign TextVAlign { get => (SelectedElement as TextElement)?.VerticalAlign ?? VerticalAlign.Top; set => ApplyText(t => t with { VerticalAlign = value }); }

    public double LetterSpacing
    {
        get => (SelectedElement as TextElement)?.LetterSpacingPt ?? 0;
        set => ApplyText(t => t with { LetterSpacingPt = Math.Clamp(value, -2, 20) });
    }
    public double LineSpacing
    {
        get => (SelectedElement as TextElement)?.LineSpacing ?? 1;
        set => ApplyText(t => t with { LineSpacing = Math.Clamp(value, 0.5, 3) });
    }
    public string BoxFill
    {
        get => (SelectedElement as TextElement)?.BoxFillHex ?? string.Empty;
        set { if (string.IsNullOrWhiteSpace(value) || CheckColor(value, nameof(BoxFill))) ApplyText(t => t with { BoxFillHex = NullIfBlank(value) }); }
    }
    public string BoxBorder
    {
        get => (SelectedElement as TextElement)?.BoxBorderHex ?? string.Empty;
        set { if (string.IsNullOrWhiteSpace(value) || CheckColor(value, nameof(BoxBorder))) ApplyText(t => t with { BoxBorderHex = NullIfBlank(value) }); }
    }
    public double BoxBorderWidth
    {
        get => (SelectedElement as TextElement)?.BoxBorderWidthMm ?? 0;
        set => ApplyText(t => t with { BoxBorderWidthMm = Math.Clamp(value, 0, 5) });
    }
    public double BoxRadius
    {
        get => (SelectedElement as TextElement)?.BoxCornerRadiusMm ?? 0;
        set => ApplyText(t => t with { BoxCornerRadiusMm = Math.Clamp(value, 0, 20) });
    }
    public string TextColor
    {
        get => (SelectedElement as TextElement)?.ColorHex ?? "#000000";
        set { if (CheckColor(value, nameof(TextColor))) ApplyText(t => t with { ColorHex = value }); }
    }

    // ---------- inspector: shapes ----------
    public ShapeKind ShapeType { get => (SelectedElement as ShapeElement)?.Shape ?? ShapeKind.Rectangle; set => ApplyShape(s => s with { Shape = value }); }
    public double StrokeWidth { get => (SelectedElement as ShapeElement)?.StrokeWidthMm ?? 0; set => ApplyShape(s => s with { StrokeWidthMm = Math.Clamp(value, 0, 20) }); }
    public double CornerRadius { get => (SelectedElement as ShapeElement)?.CornerRadiusMm ?? 0; set => ApplyShape(s => s with { CornerRadiusMm = Math.Clamp(value, 0, 50) }); }

    public string StrokeColor
    {
        get => (SelectedElement as ShapeElement)?.StrokeColorHex ?? "#000000";
        set { if (CheckColor(value, nameof(StrokeColor))) ApplyShape(s => s with { StrokeColorHex = value }); }
    }

    /// <summary>Fill colour; empty means transparent.</summary>
    public string FillColor
    {
        get => (SelectedElement as ShapeElement)?.FillColorHex ?? string.Empty;
        set
        {
            if (!CheckColor(value, nameof(FillColor), allowEmpty: true)) return;
            ApplyShape(s => s with { FillColorHex = string.IsNullOrWhiteSpace(value) ? null : value });
        }
    }

    // ---------- inspector: barcode / QR ----------
    public string BarcodeContent { get => (SelectedElement as BarcodeElement)?.Content ?? string.Empty; set => ApplyBarcode(b => b with { Content = value ?? string.Empty }); }
    public BarcodeSymbology BarcodeType { get => (SelectedElement as BarcodeElement)?.Symbology ?? BarcodeSymbology.Code128; set => ApplyBarcode(b => b with { Symbology = value }); }
    public string BarcodeForeground
    {
        get => (SelectedElement as BarcodeElement)?.ForegroundHex ?? "#000000";
        set { if (CheckColor(value, nameof(BarcodeForeground))) { ApplyBarcode(b => b with { ForegroundHex = value }); OnPropertyChanged(nameof(BarcodeColorWarning)); } }
    }

    public string BarcodeBackground
    {
        get => (SelectedElement as BarcodeElement)?.BackgroundHex ?? "#FFFFFF";
        set { if (CheckColor(value, nameof(BarcodeBackground), allowEmpty: true)) { ApplyBarcode(b => b with { BackgroundHex = value ?? string.Empty }); OnPropertyChanged(nameof(BarcodeColorWarning)); } }
    }

    /// <summary>Why the chosen barcode colours may not scan (empty when they are fine).</summary>
    public string BarcodeColorWarning => SelectedElement is BarcodeElement b ? BarcodeColors.ScanWarning(b.ForegroundHex, b.BackgroundHex) ?? string.Empty : string.Empty;

    public bool BarcodeShowText { get => (SelectedElement as BarcodeElement)?.ShowText ?? true; set => ApplyBarcode(b => b with { ShowText = value }); }
    public QrErrorCorrection BarcodeEc { get => (SelectedElement as BarcodeElement)?.ErrorCorrection ?? QrErrorCorrection.Medium; set => ApplyBarcode(b => b with { ErrorCorrection = value }); }

    // ---------- inspector: images ----------
    public string ImagePath => (SelectedElement as ImageElement)?.AssetPath ?? string.Empty;
    public ImageFit ImageFitMode { get => (SelectedElement as ImageElement)?.Fit ?? ImageFit.Fit; set => ApplyImage(i => i with { Fit = value }); }
    public double ImageBorderWidth { get => (SelectedElement as ImageElement)?.BorderWidthMm ?? 0; set => ApplyImage(i => i with { BorderWidthMm = Math.Clamp(value, 0, 20) }); }

    public string ImageBorderColor
    {
        get => (SelectedElement as ImageElement)?.BorderColorHex ?? string.Empty;
        set
        {
            if (!CheckColor(value, nameof(ImageBorderColor), allowEmpty: true)) return;
            ApplyImage(i => i with { BorderColorHex = string.IsNullOrWhiteSpace(value) ? null : value });
        }
    }

    public double CropLeft { get => (SelectedElement as ImageElement)?.CropLeft ?? 0; set => ApplyImage(i => i with { CropLeft = Math.Clamp(value, 0, Math.Max(0, Math.Min(0.9, 0.95 - i.CropRight))) }); }
    public double CropTop { get => (SelectedElement as ImageElement)?.CropTop ?? 0; set => ApplyImage(i => i with { CropTop = Math.Clamp(value, 0, Math.Max(0, Math.Min(0.9, 0.95 - i.CropBottom))) }); }
    public double CropRight { get => (SelectedElement as ImageElement)?.CropRight ?? 0; set => ApplyImage(i => i with { CropRight = Math.Clamp(value, 0, Math.Max(0, Math.Min(0.9, 0.95 - i.CropLeft))) }); }
    public double CropBottom { get => (SelectedElement as ImageElement)?.CropBottom ?? 0; set => ApplyImage(i => i with { CropBottom = Math.Clamp(value, 0, Math.Max(0, Math.Min(0.9, 0.95 - i.CropTop))) }); }

    [RelayCommand]
    private void ChooseImage()
    {
        if (SelectedElement is not ImageElement) return;
        var path = _dialogs.PickOpenFile("Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif");
        if (path is not null) ApplyImage(i => i with { AssetPath = path });
    }
}
