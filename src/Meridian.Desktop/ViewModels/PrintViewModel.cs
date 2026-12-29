using System.Collections.ObjectModel;
using System.IO;
using System.Printing;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Core.Design;
using Meridian.Core.Licensing;
using Meridian.Core.Pdf;
using Meridian.Core.Printing;
using Meridian.Core.Projects;
using Meridian.Core.Records;
using Meridian.Core.Rendering;
using Meridian.Desktop.Rendering;
using Meridian.Desktop.Services;
using Serilog;

namespace Meridian.Desktop.ViewModels;

public sealed record PaperChoice(string Label, PaperSize? Size)
{
    public override string ToString() => Label;
}

public sealed record DuplexChoice(string Label, DuplexMode Value);

/// <summary>
/// Print setup: printer, paper, margins, bleed, crop marks, cards per sheet, front/back (duplex), scaling and resolution, with a
/// live preview of every sheet. Can print to a printer or save the sheets as a PDF of exact paper size. Uses the cards of the
/// "Card data" page (all records or a range) or, without data, copies of the open design.
/// </summary>
public sealed partial class PrintViewModel : ViewModelBase
{
    private const int PreviewDpi = 110;
    private readonly ProjectSession _project;
    private readonly CardDataSession _data;
    private readonly WpfCardRenderer _cardRenderer;
    private readonly SheetRenderer _sheets;
    private readonly IDialogService _dialogs;
    private readonly ISettingsService _settings;
    private readonly LicenseService _license;
    private readonly CardDesign? _singleCard;
    private CancellationTokenSource? _cts;
    private IReadOnlyList<SheetPage> _pages = Array.Empty<SheetPage>();
    private SheetGrid? _grid;
    private SheetSettings _current = new();
    private bool _loading = true;

    public PrintViewModel(ProjectSession project, CardDataSession data, WpfCardRenderer cardRenderer, SheetRenderer sheets,
        IDialogService dialogs, ISettingsService settings, LicenseService license, PrintSelection selection)
    {
        _project = project; _data = data; _cardRenderer = cardRenderer; _sheets = sheets; _dialogs = dialogs; _settings = settings; _license = license;

        PaperChoices = new List<PaperChoice>(PaperSize.Standard.Select(p => new PaperChoice(p.ToString(), p))) { new("Custom size...", null) };
        DuplexChoices = new[]
        {
            new DuplexChoice("Single-sided", DuplexMode.None),
            new DuplexChoice("Double-sided, flip on long edge", DuplexMode.LongEdge),
            new DuplexChoice("Double-sided, flip on short edge", DuplexMode.ShortEdge),
        };
        LoadPrinters();
        var s = project.Output?.Sheet ?? settings.Current.Sheet;
        Apply(s);
        _singleCard = selection.Card?.Design;
        UsesData = _singleCard is null && data.HasData && data.RecordCount > 0;
        RecordCountText = selection.Card is { } one ? $"One cardholder: {one.Label}"
            : UsesData ? $"{data.RecordCount:N0} record(s) from the Card data page" : "No data file open: copies of the open design are printed";
        if (_singleCard is not null) DesignCopiesText = "1";
        _loading = false;
        SelectedDuplex ??= DuplexChoices[0];
        _ = RefreshAsync();
    }

    // ---------- printer ----------
    public ObservableCollection<string> Printers { get; } = new();
    [ObservableProperty] private string? _selectedPrinter;
    [ObservableProperty] private string _printerNote = string.Empty;

    // ---------- paper ----------
    public IReadOnlyList<PaperChoice> PaperChoices { get; }
    [ObservableProperty] private PaperChoice _selectedPaper = null!;
    [ObservableProperty] private string _customWidthText = "210";
    [ObservableProperty] private string _customHeightText = "297";
    public bool IsCustomPaper => SelectedPaper?.Size is null;
    [ObservableProperty] private bool _landscape;

    // ---------- layout ----------
    [ObservableProperty] private string _marginLeftText = "10";
    [ObservableProperty] private string _marginTopText = "10";
    [ObservableProperty] private string _marginRightText = "10";
    [ObservableProperty] private string _marginBottomText = "10";
    [ObservableProperty] private string _spacingXText = "2";
    [ObservableProperty] private string _spacingYText = "2";
    [ObservableProperty] private string _bleedText = "0";
    [ObservableProperty] private string _scaleText = "100";
    [ObservableProperty] private string _frontXText = "0";
    partial void OnFrontXTextChanged(string value) => QueueRefresh();
    [ObservableProperty] private string _frontYText = "0";
    partial void OnFrontYTextChanged(string value) => QueueRefresh();
    [ObservableProperty] private string _backXText = "0";
    partial void OnBackXTextChanged(string value) => QueueRefresh();
    [ObservableProperty] private string _backYText = "0";
    partial void OnBackYTextChanged(string value) => QueueRefresh();
    [ObservableProperty] private bool _autoArrange = true;
    [ObservableProperty] private string _columnsText = "1";
    [ObservableProperty] private string _rowsText = "1";
    [ObservableProperty] private bool _cropMarks;
    [ObservableProperty] private bool _registrationMarks;

    // ---------- sides / quality ----------
    public IReadOnlyList<DuplexChoice> DuplexChoices { get; }
    [ObservableProperty] private DuplexChoice? _selectedDuplex;
    [ObservableProperty] private bool _printBacks;
    public IReadOnlyList<int> Dpis { get; } = new[] { 150, 300, 600 };
    [ObservableProperty] private int _selectedDpi = 300;
    [ObservableProperty] private string _copiesText = "1";

    // ---------- which cards ----------
    public bool UsesData { get; }
    public bool UsesDataInverse => !UsesData;
    public bool AutoArrangeInverse => !AutoArrange;
    public string RecordCountText { get; }
    [ObservableProperty] private bool _rangeOnly;
    [ObservableProperty] private string _rangeFrom = string.Empty;
    [ObservableProperty] private string _rangeTo = string.Empty;
    [ObservableProperty] private string _designCopiesText = string.Empty;

    // ---------- preview ----------
    [ObservableProperty] private BitmapSource? _previewImage;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private string _warnings = string.Empty;
    [ObservableProperty] private string _pageLabel = string.Empty;
    [ObservableProperty] private int _previewPage;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private double _progressMax = 1;

    // changing any option refreshes the preview (debounced by the single-flight guard in RefreshAsync)
    partial void OnSelectedPaperChanged(PaperChoice value) { OnPropertyChanged(nameof(IsCustomPaper)); QueueRefresh(); }
    partial void OnCustomWidthTextChanged(string value) => QueueRefresh();
    partial void OnCustomHeightTextChanged(string value) => QueueRefresh();
    partial void OnLandscapeChanged(bool value) => QueueRefresh();
    partial void OnMarginLeftTextChanged(string value) => QueueRefresh();
    partial void OnMarginTopTextChanged(string value) => QueueRefresh();
    partial void OnMarginRightTextChanged(string value) => QueueRefresh();
    partial void OnMarginBottomTextChanged(string value) => QueueRefresh();
    partial void OnSpacingXTextChanged(string value) => QueueRefresh();
    partial void OnSpacingYTextChanged(string value) => QueueRefresh();
    partial void OnBleedTextChanged(string value) => QueueRefresh();
    partial void OnScaleTextChanged(string value) => QueueRefresh();
    partial void OnAutoArrangeChanged(bool value) { OnPropertyChanged(nameof(AutoArrangeInverse)); QueueRefresh(); }
    partial void OnColumnsTextChanged(string value) => QueueRefresh();
    partial void OnRowsTextChanged(string value) => QueueRefresh();
    partial void OnCropMarksChanged(bool value) => QueueRefresh();
    partial void OnRegistrationMarksChanged(bool value) => QueueRefresh();
    partial void OnSelectedDuplexChanged(DuplexChoice? value) => QueueRefresh();
    partial void OnPrintBacksChanged(bool value) => QueueRefresh();
    partial void OnSelectedDpiChanged(int value) => QueueRefresh();
    partial void OnRangeOnlyChanged(bool value) => QueueRefresh();
    partial void OnRangeFromChanged(string value) => QueueRefresh();
    partial void OnRangeToChanged(string value) => QueueRefresh();
    partial void OnDesignCopiesTextChanged(string value) => QueueRefresh();
    partial void OnPreviewPageChanged(int value) => RenderPreviewPage();

    private bool _refreshQueued;
    private void QueueRefresh()
    {
        if (_loading || _refreshQueued) return;
        _refreshQueued = true;
        System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(async () =>
        {
            _refreshQueued = false;
            await RefreshAsync();
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    // ---------- settings <-> UI ----------
    private void Apply(SheetSettings s)
    {
        SelectedPaper = PaperChoices.FirstOrDefault(p => p.Size is { } size && size.WidthMm == s.Paper.WidthMm && size.HeightMm == s.Paper.HeightMm)
                        ?? PaperChoices[^1];
        CustomWidthText = Num(s.Paper.WidthMm); CustomHeightText = Num(s.Paper.HeightMm);
        Landscape = s.Orientation == PaperOrientation.Landscape;
        MarginLeftText = Num(s.MarginLeftMm); MarginTopText = Num(s.MarginTopMm); MarginRightText = Num(s.MarginRightMm); MarginBottomText = Num(s.MarginBottomMm);
        SpacingXText = Num(s.SpacingXMm); SpacingYText = Num(s.SpacingYMm); BleedText = Num(s.BleedMm); ScaleText = Num(s.ScalePercent);
        AutoArrange = s.AutoArrange; ColumnsText = s.Columns.ToString(); RowsText = s.Rows.ToString();
        CropMarks = s.CropMarks; RegistrationMarks = s.RegistrationMarks;
        PrintBacks = s.PrintBacks; SelectedDuplex = DuplexChoices.First(d => d.Value == s.Duplex);
        FrontXText = Num(s.FrontOffsetXMm); FrontYText = Num(s.FrontOffsetYMm); BackXText = Num(s.BackOffsetXMm); BackYText = Num(s.BackOffsetYMm);
        SelectedDpi = Dpis.Contains(s.Dpi) ? s.Dpi : 300; CopiesText = s.Copies.ToString();
    }

    private static string Num(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    private static double ParseMm(string text, string what)
    {
        if (double.TryParse(text?.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) return v;
        throw new SheetLayoutException($"'{text}' is not a valid number for {what}.");
    }

    private static int ParseInt(string text, string what)
    {
        if (int.TryParse(text?.Trim(), out var v)) return v;
        throw new SheetLayoutException($"'{text}' is not a valid whole number for {what}.");
    }

    /// <summary>Builds the settings from the form. Throws <see cref="SheetLayoutException"/> with a clear message for invalid input.</summary>
    private SheetSettings ReadSettings()
    {
        var paper = SelectedPaper.Size ?? PaperSize.Custom(ParseMm(CustomWidthText, "the paper width"), ParseMm(CustomHeightText, "the paper height"));
        return new SheetSettings
        {
            Paper = paper,
            Orientation = Landscape ? PaperOrientation.Landscape : PaperOrientation.Portrait,
            MarginLeftMm = ParseMm(MarginLeftText, "the left margin"), MarginTopMm = ParseMm(MarginTopText, "the top margin"),
            MarginRightMm = ParseMm(MarginRightText, "the right margin"), MarginBottomMm = ParseMm(MarginBottomText, "the bottom margin"),
            SpacingXMm = ParseMm(SpacingXText, "the horizontal spacing"), SpacingYMm = ParseMm(SpacingYText, "the vertical spacing"),
            BleedMm = ParseMm(BleedText, "the bleed"), ScalePercent = ParseMm(ScaleText, "the scale"),
            AutoArrange = AutoArrange, Columns = ParseInt(ColumnsText, "columns"), Rows = ParseInt(RowsText, "rows"),
            CropMarks = CropMarks, RegistrationMarks = RegistrationMarks,
            PrintBacks = PrintBacks, Duplex = SelectedDuplex?.Value ?? DuplexMode.None,
            FrontOffsetXMm = ParseMm(FrontXText, "a calibration offset"), FrontOffsetYMm = ParseMm(FrontYText, "a calibration offset"), BackOffsetXMm = ParseMm(BackXText, "a calibration offset"), BackOffsetYMm = ParseMm(BackYText, "a calibration offset"),
            Dpi = SelectedDpi, Copies = ParseInt(CopiesText, "copies")
        };
    }

    // ---------- plan ----------
    private sealed record Plan(SheetSettings Settings, SheetGrid Grid, IReadOnlyList<SheetPage> Pages, Func<int, CardDesign> DesignFor, int CardCount);

    private Plan BuildPlan()
    {
        var settings = ReadSettings();
        var design = _singleCard ?? _project.Editor.Design;
        var grid = SheetPlanner.CreateGrid(design.Size, settings);

        IReadOnlyList<int> indices;
        Func<int, CardDesign> designFor;
        if (UsesData)
        {
            int? from = null, to = null;
            if (RangeOnly)
            {
                from = string.IsNullOrWhiteSpace(RangeFrom) ? null : ParseInt(RangeFrom, "the first record");
                to = string.IsNullOrWhiteSpace(RangeTo) ? null : ParseInt(RangeTo, "the last record");
            }
            try { indices = RecordSelection.Range(_data.RecordCount, from, to); }
            catch (ArgumentException ex) { throw new SheetLayoutException(ex.Message); }

            var plan = _data.GetPlan();
            if (!plan.IsComplete) throw new SheetLayoutException($"These fields have no column yet: {string.Join(", ", plan.MissingFields)}. Map them on the Card data page first.");
            var request = _data.CreateBulkRequest(indices, skipRecordsWithErrors: false);
            designFor = i => RecordBinder.Bind(request.Design, request.Mapping, RecordBinder.GetRecord(request.Table, i), request.ImageBaseDirectory).Design;
        }
        else
        {
            var count = string.IsNullOrWhiteSpace(DesignCopiesText) ? grid.CardsPerSheet : ParseInt(DesignCopiesText, "the number of cards");
            if (count < 1 || count > 100_000) throw new SheetLayoutException("The number of cards must be between 1 and 100,000.");
            indices = Enumerable.Range(0, count).ToList();
            designFor = _ => design;
        }

        var pages = SheetPlanner.Paginate(indices.Count, grid, settings, indices);
        return new Plan(settings, grid, pages, designFor, indices.Count);
    }

    private Plan? _plan;

    [RelayCommand]
    private Task RefreshAsync()
    {
        try
        {
            _plan = BuildPlan();
            _current = _plan.Settings;
            _grid = _plan.Grid;
            _pages = _plan.Pages;
            ErrorMessage = null;
            var g = _plan.Grid;
            Summary = $"{g.CardsPerSheet} card(s) per sheet ({g.Columns} x {g.Rows}), {_pages.Count} sheet(s) for {_plan.CardCount:N0} card(s); " +
                      $"printed card size {g.TrimWidthMm:0.#} x {g.TrimHeightMm:0.#} mm on {g.PageWidthMm:0.#} x {g.PageHeightMm:0.#} mm paper.";
            Warnings = string.Join(Environment.NewLine, g.Warnings);
            PreviewPage = Math.Clamp(PreviewPage, 0, Math.Max(0, _pages.Count - 1));
            RenderPreviewPage();
        }
        catch (SheetLayoutException ex)
        {
            _plan = null;
            PreviewImage = null;
            Summary = string.Empty;
            PageLabel = string.Empty;
            ErrorMessage = ex.Message;
        }
        return Task.CompletedTask;
    }

    private void RenderPreviewPage()
    {
        if (_plan is null || _pages.Count == 0) { PreviewImage = null; PageLabel = string.Empty; return; }
        var page = _pages[Math.Clamp(PreviewPage, 0, _pages.Count - 1)];
        PageLabel = $"Sheet {page.PageNumber} of {_pages.Count} ({page.Side.ToString().ToLowerInvariant()} side)";
        try
        {
            // the preview tolerates problems (shows a marker) so the layout can still be judged
            var visual = _sheets.DrawSheet(page, _plan.Grid, _plan.Settings, _plan.DesignFor, 150, strict: false);
            var (w, h) = SheetPlanner.SheetPixels(_plan.Grid, PreviewDpi);
            var target = new RenderTargetBitmap(w, h, PreviewDpi, PreviewDpi, System.Windows.Media.PixelFormats.Pbgra32);
            target.Render(visual);
            target.Freeze();
            PreviewImage = target;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warning(ex, "Preview failed");
            ErrorMessage = "The preview could not be drawn: " + ex.Message;
        }
    }

    [RelayCommand] private void PreviousPage() { if (PreviewPage > 0) PreviewPage--; }
    [RelayCommand] private void NextPage() { if (PreviewPage < _pages.Count - 1) PreviewPage++; }

    // ---------- printers ----------
    private void LoadPrinters()
    {
        try
        {
            using var server = new LocalPrintServer();
            foreach (var q in server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections }).OrderBy(q => q.Name))
                Printers.Add(q.Name);
            using var def = LocalPrintServer.GetDefaultPrintQueue();
            SelectedPrinter = Printers.Contains(def.Name) ? def.Name : Printers.FirstOrDefault();
        }
        catch (Exception ex) when (ex is PrintSystemException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "Could not list printers");
            PrinterNote = "No printer could be found (is the Print Spooler service running?). You can still save the sheets as a PDF.";
        }
        if (Printers.Count == 0 && string.IsNullOrEmpty(PrinterNote))
            PrinterNote = "No printer is installed. You can still save the sheets as a PDF.";
    }

    // ---------- print ----------
    [RelayCommand]
    private async Task PrintAsync()
    {
        await RefreshAsync();
        if (_plan is null) return;
        if (!_license.CanUseFullFeatures) { ErrorMessage = "The trial has ended. Activate a license in About to print."; return; }
        if (string.IsNullOrWhiteSpace(SelectedPrinter)) { ErrorMessage = "Choose a printer first (or use Save as PDF)."; return; }
        var plan = _plan;
        PersistSettings(plan.Settings);

        await RunSafeAsync(() =>
        {
            try
            {
                using var server = new LocalPrintServer();
                PrintQueue queue;
                try { queue = new PrintQueue(server, SelectedPrinter); }
                catch (PrintQueueException ex) { throw new InvalidOperationException($"The printer '{SelectedPrinter}' is not available: {ex.Message}", ex); }

                var ticket = BuildTicket(queue, plan.Settings, plan.Grid, out var duplexNote);
                var dialog = new PrintDialog { PrintQueue = queue, PrintTicket = ticket };
                var paginator = new SheetPaginator(_sheets, plan.Pages, plan.Grid, plan.Settings, plan.DesignFor);
                dialog.PrintDocument(paginator, $"Meridian - {_project.Name}");
                StatusMessage = $"Sent {plan.Pages.Count} sheet(s) to '{SelectedPrinter}'." + (duplexNote is null ? string.Empty : " " + duplexNote);
            }
            catch (CardRenderException ex)
            {
                throw new InvalidOperationException("Printing stopped because a card cannot be drawn: " + ex.Message, ex);
            }
            catch (PrintQueueException ex)
            {
                throw new InvalidOperationException($"The printer reported a problem: {ex.Message}. Check that it is on, has paper and is not paused.", ex);
            }
            catch (PrintSystemException ex)
            {
                throw new InvalidOperationException($"Printing failed: {ex.Message}", ex);
            }
            return Task.CompletedTask;
        }, "Printing...");
    }

    private static PrintTicket BuildTicket(PrintQueue queue, SheetSettings s, SheetGrid grid, out string? note)
    {
        note = null;
        var ticket = queue.UserPrintTicket ?? new PrintTicket();
        var capabilities = queue.GetPrintCapabilities();

        // the media size is always given portrait (short x long); orientation is a separate setting
        var shortSide = Math.Min(grid.PageWidthMm, grid.PageHeightMm) / 25.4 * 96;
        var longSide = Math.Max(grid.PageWidthMm, grid.PageHeightMm) / 25.4 * 96;
        ticket.PageMediaSize = new PageMediaSize(shortSide, longSide);
        ticket.PageOrientation = s.Orientation == PaperOrientation.Landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        ticket.CopyCount = s.Copies;
        ticket.PageScalingFactor = 100;   // Meridian already draws at the final size; the driver must not rescale
        ticket.PageResolution = new PageResolution(s.Dpi, s.Dpi);

        if (s.PrintBacks && s.Duplex != DuplexMode.None)
        {
            var want = s.Duplex == DuplexMode.LongEdge ? Duplexing.TwoSidedLongEdge : Duplexing.TwoSidedShortEdge;
            if (capabilities.DuplexingCapability.Contains(want)) ticket.Duplexing = want;
            else
            {
                ticket.Duplexing = Duplexing.OneSided;
                note = "This printer does not support automatic double-sided printing, so each back is printed on its own sheet: turn the paper over and reload it for the back sheets.";
            }
        }
        else
        {
            ticket.Duplexing = Duplexing.OneSided;
        }

        var merged = queue.MergeAndValidatePrintTicket(queue.UserPrintTicket ?? new PrintTicket(), ticket);
        return merged.ValidatedPrintTicket;
    }

    // ---------- PDF ----------
    [RelayCommand]
    private async Task SavePdfAsync()
    {
        await RefreshAsync();
        if (_plan is null) return;
        if (!_license.CanUseFullFeatures) { ErrorMessage = "The trial has ended. Activate a license in About to export."; return; }
        var path = _dialogs.PickSaveFile("PDF document (*.pdf)|*.pdf", OutputNamer.Sanitize(_project.Name, "cards") + "_sheets.pdf");
        if (path is null) return;
        var plan = _plan;
        PersistSettings(plan.Settings);

        _cts = new CancellationTokenSource();
        IsWorking = true;
        ProgressMax = Math.Max(1, plan.Pages.Count);
        ProgressValue = 0;
        await RunSafeAsync(async () =>
        {
            var temp = path + ".part";
            try
            {
                using (var pdf = new PdfStreamWriter(new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None), Path.GetFileNameWithoutExtension(path)))
                {
                    for (var i = 0; i < plan.Pages.Count; i++)
                    {
                        _cts.Token.ThrowIfCancellationRequested();
                        ProgressText = $"Sheet {i + 1} of {plan.Pages.Count}";
                        var bitmap = _sheets.RenderBitmap(plan.Pages[i], plan.Grid, plan.Settings, plan.DesignFor, plan.Settings.Dpi, strict: true);
                        var stride = bitmap.PixelWidth * 4;
                        var pixels = new byte[stride * bitmap.PixelHeight];
                        bitmap.CopyPixels(pixels, stride, 0);
                        pdf.AddBgraPage(plan.Grid.PageWidthMm, plan.Grid.PageHeightMm, bitmap.PixelWidth, bitmap.PixelHeight, pixels);
                        ProgressValue = i + 1;
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);   // keep the window responsive
                    }
                    pdf.Finish();
                }
                File.Move(temp, path, overwrite: true);
                StatusMessage = $"Saved {plan.Pages.Count} sheet(s) to {Path.GetFileName(path)}.";
            }
            catch
            {
                try { File.Delete(temp); } catch (IOException) { }
                throw;
            }
        }, "Creating PDF...");
        IsWorking = false;
        _cts?.Dispose();
        _cts = null;
    }

    [RelayCommand] private void CancelWork() => _cts?.Cancel();

    private void PersistSettings(SheetSettings s)
    {
        _project.SetOutput((_project.Output ?? new OutputSettings()) with { Sheet = s });
        try { _settings.Save(_settings.Current with { Sheet = s }); }
        catch (IOException ex) { Log.Warning(ex, "Could not save print defaults"); }
    }
}
