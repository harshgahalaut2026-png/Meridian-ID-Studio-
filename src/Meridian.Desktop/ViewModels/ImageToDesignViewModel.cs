using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Configuration;
using Meridian.Core.Design;
using Meridian.Core.Projects;
using Meridian.Core.Reconstruction;
using Meridian.Core.Rendering;
using Meridian.Desktop.Helpers;
using Meridian.Desktop.Services;
using Serilog;

namespace Meridian.Desktop.ViewModels;

public sealed record ModeChoice(ProcessingMode Mode, string Label);

/// <summary>One detected element in the review list. The user can leave it out or correct recognised text before it is inserted.</summary>
public sealed partial class ElementRow : ObservableObject
{
    public ElementRow(DetectedElement element)
    {
        Element = element;
        _include = true;
        _text = element.Text ?? string.Empty;
    }

    public DetectedElement Element { get; }
    [ObservableProperty] private bool _include;
    [ObservableProperty] private string _text;

    public bool IsText => Element.Kind == DetectedKind.Text;

    public string Kind => Element.Kind switch
    {
        DetectedKind.Text => "Text",
        DetectedKind.Rectangle => Element.FillHex is null ? "Border" : "Rectangle",
        DetectedKind.Ellipse => "Ellipse",
        DetectedKind.Line => "Line",
        DetectedKind.Photo => "Photo (image)",
        DetectedKind.Graphic => "Graphic (image)",
        DetectedKind.TextRegion => "Unread text (image)",
        DetectedKind.Code => "Code",
        _ => Element.Kind.ToString()
    };

    public string Detail => Element.Kind switch
    {
        DetectedKind.Text => Element.Text ?? string.Empty,
        DetectedKind.Code => $"{Element.CodeFormat}: {Element.CodeData}",
        _ => Element.Note ?? string.Empty
    };

    /// <summary>The detector's own score (not a measured accuracy).</summary>
    public string Confidence => Element.Confidence.ToString("P0", CultureInfo.CurrentCulture);
    public string Review => Element.NeedsReview || Element.Confidence < 0.6 ? "Review" : string.Empty;
    public string Bounds => $"{Element.X}, {Element.Y}  {Element.Width} x {Element.Height} px";

    public DetectedElement Current => IsText ? Element with { Text = Text } : Element;
}

/// <summary>Workspace for rebuilding an imported image as editable objects. The result only reaches the open design when the user accepts it.</summary>
public sealed partial class ImageToDesignViewModel : ViewModelBase
{
    private readonly ImageAnalysisService _analysis;
    private readonly DesignReconstructor _reconstructor;
    private readonly ICardImageRenderer _renderer;
    private readonly ISettingsService _settings;
    private readonly CloudCredentialStore _credentials;
    private readonly IDialogService _dialogs;
    private readonly ProjectSession _session;
    private readonly INavigationService _navigation;
    private readonly AppPaths _paths;

    private RawImage? _original;       // exactly as imported (after any rotation the user asked for)
    private AnalysisResult? _result;
    private ReconstructionOutcome? _outcome;
    private string? _assetDirectory;
    private CancellationTokenSource? _cts;

    public ImageToDesignViewModel(ImageAnalysisService analysis, DesignReconstructor reconstructor, ICardImageRenderer renderer, ISettingsService settings,
        CloudCredentialStore credentials, IDialogService dialogs, ProjectSession session, INavigationService navigation, AppPaths paths)
    {
        _analysis = analysis; _reconstructor = reconstructor; _renderer = renderer; _settings = settings;
        _credentials = credentials; _dialogs = dialogs; _session = session; _navigation = navigation; _paths = paths;

        ModeChoices = new[]
        {
            new ModeChoice(ProcessingMode.Offline, "Offline AI (nothing leaves this PC)"),
            new ModeChoice(ProcessingMode.Cloud, "Cloud AI (uploads after you confirm)"),
            new ModeChoice(ProcessingMode.Automatic, "Automatic / Both (local first)")
        };
        var s = settings.Current;
        _selectedMode = ModeChoices.First(m => m.Mode == s.AiMode);
        _cloudEndpoint = s.CloudAi.Endpoint;
        _cloudModel = s.CloudAi.Model;
        _timeoutText = s.CloudAi.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        _retriesText = s.CloudAi.MaxRetries.ToString(CultureInfo.InvariantCulture);
        _maxSideText = s.CloudAi.MaxImageSidePx.ToString(CultureInfo.InvariantCulture);
        _maxUploadText = s.CloudAi.MaxUploadKb.ToString(CultureInfo.InvariantCulture);
        _hasStoredKey = credentials.HasKey;
        RefreshProviderStatus();
    }

    public IReadOnlyList<ModeChoice> ModeChoices { get; }
    public ObservableCollection<ElementRow> Rows { get; } = new();
    public ObservableCollection<string> Warnings { get; } = new();
    public ObservableCollection<string> Corrections { get; } = new();

    [ObservableProperty] private ModeChoice _selectedMode;
    [ObservableProperty] private BitmapSource? _originalPreview;
    [ObservableProperty] private BitmapSource? _reconstructionPreview;
    [ObservableProperty] private string _imageInfo = "Import an image of a business card, badge or other design.";
    [ObservableProperty] private string _dpiText = "300";
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private string _reportText = string.Empty;
    [ObservableProperty] private string _modeUsedText = string.Empty;
    [ObservableProperty] private string _qualityText = string.Empty;
    [ObservableProperty] private bool _showOverlay;
    [ObservableProperty] private double _overlayOpacity = 0.5;
    [ObservableProperty] private ElementRow? _selectedRow;
    [ObservableProperty] private bool _hasResult;
    [ObservableProperty] private bool _hasImage;

    [ObservableProperty] private string _cloudEndpoint;
    [ObservableProperty] private string _cloudModel;
    [ObservableProperty] private string _timeoutText;
    [ObservableProperty] private string _retriesText;
    [ObservableProperty] private string _maxSideText;
    [ObservableProperty] private string _maxUploadText;
    [ObservableProperty] private bool _hasStoredKey;
    [ObservableProperty] private string _providerStatus = string.Empty;

    public string OfflineStatus
    {
        get
        {
            var s = _analysis.OfflineStatus;
            return (s.Available ? "Offline text recognition: ready. " : "Offline text recognition: not installed. ") + s.Message;
        }
    }

    public string PrivacyNote =>
        "Offline mode never sends your image anywhere. Cloud mode uploads a copy only after you confirm each time. " +
        "Use this for your own cards, staff and event badges, membership cards and marketing material - not to copy government-issued ID documents.";

    partial void OnSelectedModeChanged(ModeChoice value)
    {
        _settings.Save(_settings.Current with { AiMode = value.Mode });
    }

    // ------------------------------------------------------------------ import

    [RelayCommand]
    private Task ImportAsync()
    {
        var path = _dialogs.PickOpenFile(ImageImport.DialogFilter);
        return path is null ? Task.CompletedTask : LoadFileAsync(path);
    }

    /// <summary>Also used by drag-and-drop. The file is only read, never changed.</summary>
    public Task LoadFileAsync(string path) => RunSafeAsync(async () =>
    {
        var imported = await Task.Run(() => ImageImport.Load(path));
        SetImage(imported.Image);
        DpiText = imported.Dpi.ToString("0", CultureInfo.InvariantCulture);
        ImageInfo = $"{imported.FileName} - {imported.Image.Width} x {imported.Image.Height} px, {imported.Format}, " +
                    (imported.DpiAssumed ? "resolution not stored in the file (300 dpi assumed; change it below)" : $"{imported.Dpi:0} dpi");
        StatusMessage = "Image loaded. Choose a processing mode and press Scan image.";
    });

    private void SetImage(RawImage image)
    {
        _original = image;
        OriginalPreview = BitmapConversion.ToBitmapSource(image);
        ClearResult();
        HasImage = true;
    }

    private void ClearResult()
    {
        _result = null; _outcome = null;
        Rows.Clear(); Warnings.Clear(); Corrections.Clear();
        ReconstructionPreview = null;
        ReportText = string.Empty; ModeUsedText = string.Empty; QualityText = string.Empty;
        HasResult = false;
    }

    [RelayCommand]
    private void Rotate()
    {
        if (_original is null) return;
        var rotated = ImageOps.Rotate(_original, 90);
        SetImage(rotated);
        ImageInfo += " (rotated 90 degrees in Meridian only; the file is unchanged)";
    }

    // ------------------------------------------------------------------ analysis

    [RelayCommand]
    private Task ScanAsync() => RunSafeAsync(async () =>
    {
        if (_original is null) throw new InvalidOperationException("Import an image first.");
        var cloud = ReadCloudSettings();
        if (SelectedMode.Mode == ProcessingMode.Cloud && cloud.Validate() is { } problem) throw new InvalidOperationException(problem);
        PersistCloudSettings(cloud);
        _ = ParseDpi();

        ClearResult();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        ProgressValue = 0;
        var progress = new Progress<AnalysisProgress>(p => { ProgressValue = p.Fraction; ProgressText = p.Stage; });
        try
        {
            var result = await _analysis.AnalyzeAsync(_original, new AnalysisRequest(SelectedMode.Mode, cloud), progress, ct);
            _result = result;
            foreach (var found in result.Elements.OrderBy(el => el.Y).ThenBy(el => el.X)) Rows.Add(new ElementRow(found));
            ModeUsedText = "Processing used: " + result.ModeUsed;
            _assetDirectory = Path.Combine(_paths.Root, "reconstructions", DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            await RebuildCoreAsync(ct);
            StatusMessage = "Done. Check the list on the right, then press Accept reconstruction.";
        }
        catch (OperationCanceledException)
        {
            ClearResult();
            StatusMessage = "Analysis cancelled.";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            ProgressText = string.Empty;
        }
    }, "Analysing...");

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>Re-runs the whole analysis (for example after changing the mode or settings).</summary>
    [RelayCommand]
    private Task RetryAsync() => ScanAsync();

    [RelayCommand]
    private Task UpdatePreviewAsync() => RunSafeAsync(() => RebuildCoreAsync(CancellationToken.None), "Updating preview...");

    private async Task RebuildCoreAsync(CancellationToken ct)
    {
        if (_original is null || _result is null || _assetDirectory is null) return;
        var chosen = Rows.Where(r => r.Include).Select(r => r.Current).ToList();
        var analysis = _result with { Elements = chosen };
        var dpi = ParseDpi();
        var original = _original;
        var directory = _assetDirectory;

        var outcome = await Task.Run(() => _reconstructor.Build(analysis, original, new ReconstructionOptions(directory, dpi)), ct);
        _outcome = outcome;

        var design = outcome.Design;
        var previewDpi = (int)Math.Clamp(900.0 / (design.Size.WidthMm / LengthUnits.MmPerInch), CardRenderMath.MinDpi, 300);
        var rendered = await _renderer.RenderRawAsync(design, CardSide.Front, previewDpi, false, ct);
        ReconstructionPreview = BitmapConversion.ToBitmapSource(rendered);

        var similarity = await Task.Run(() => ImageSimilarity.PixelSimilarity(original, rendered), ct);
        QualityText = $"Pixel similarity to the original: {similarity:P0}. This compares colours at low resolution; it does not say whether text was read correctly.";

        var report = outcome.Report;
        ReportText = $"{report.Summary}\nDetected {report.DetectedElements}: {report.TextObjects} text, {report.ShapeObjects} shapes, {report.ImageObjects} images, {report.CodeObjects} codes. {report.UncertainElements} uncertain.";
        Warnings.Clear();
        foreach (var w in report.Warnings.Distinct()) Warnings.Add(w);
        Corrections.Clear();
        foreach (var c in report.ManualCorrections) Corrections.Add(c);
        HasResult = true;
    }

    // ------------------------------------------------------------------ accept

    [RelayCommand]
    private void Accept()
    {
        if (_outcome is null) { ErrorMessage = "Scan an image first."; return; }
        var report = _outcome.Report;
        var warning = report.IsFlattened
            ? "Nothing editable was recovered: the result is only pictures. Insert it anyway?\n\n"
            : string.Empty;
        if (!_dialogs.Confirm("Use this reconstruction",
                warning + "This replaces the design that is open now in the Card designer (its unsaved changes are lost). You can keep editing the result there, save it as a project or a template, and then use Card data to merge a CSV file."))
            return;
        _session.Editor.Load(_outcome.Design);
        _navigation.NavigateTo<DesignerViewModel>();
    }

    // ------------------------------------------------------------------ cloud settings and key

    private double ParseDpi()
    {
        if (!double.TryParse(DpiText, NumberStyles.Float, CultureInfo.InvariantCulture, out var dpi) || dpi is < 50 or > 1200)
            throw new InvalidOperationException("Enter the image resolution as a number between 50 and 1200 dpi.");
        return dpi;
    }

    private CloudAiSettings ReadCloudSettings()
    {
        var current = _settings.Current.CloudAi;
        return current with
        {
            Endpoint = CloudEndpoint.Trim(), Model = CloudModel.Trim(),
            TimeoutSeconds = Parse(TimeoutText, current.TimeoutSeconds),
            MaxRetries = Parse(RetriesText, current.MaxRetries),
            MaxImageSidePx = Parse(MaxSideText, current.MaxImageSidePx),
            MaxUploadKb = Parse(MaxUploadText, current.MaxUploadKb)
        };

        static int Parse(string text, int fallback) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    private void PersistCloudSettings(CloudAiSettings cloud)
    {
        _settings.Save(_settings.Current with { CloudAi = cloud });
        RefreshProviderStatus();
    }

    [RelayCommand]
    private void SaveProvider()
    {
        ErrorMessage = null;
        var cloud = ReadCloudSettings();
        PersistCloudSettings(cloud);
        StatusMessage = cloud.Validate() ?? "Provider settings saved.";
    }

    /// <summary>Called by the view with the password box content. The key is stored protected and never logged.</summary>
    public void SaveApiKey(string key)
    {
        try
        {
            _credentials.Save(key);
            HasStoredKey = true;
            RefreshProviderStatus();
            StatusMessage = "API key stored for this Windows account.";
        }
        catch (ArgumentException)
        {
            ErrorMessage = "Enter an API key first.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Log.Warning("The API key could not be stored ({Type})", ex.GetType().Name);   // never log the key or the exception message
            ErrorMessage = "The API key could not be stored securely.";
        }
    }

    [RelayCommand]
    private void ClearKey()
    {
        try
        {
            _credentials.Clear();
            HasStoredKey = false;
            RefreshProviderStatus();
            StatusMessage = "Stored API key removed.";
        }
        catch (IOException ex) { ErrorMessage = ex.Message; }
    }

    private void RefreshProviderStatus()
    {
        var cloud = _settings.Current.CloudAi;
        ProviderStatus = cloud.Validate() is { } problem
            ? "Cloud provider not configured: " + problem
            : $"Cloud provider: {cloud.Host}, model {cloud.Model}. API key {(_credentials.HasKey ? "stored" : "not stored (fine for a local server)")}.";
    }
}
