using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Desktop.Helpers;
using Meridian.Desktop.Services;

namespace Meridian.Desktop.ViewModels;

public sealed partial class BarcodeViewModel : ViewModelBase
{
    private readonly IBarcodeService _barcodes;
    private readonly IDialogService _dialogs;
    private string? _decodedText;

    public BarcodeViewModel(IBarcodeService barcodes, IDialogService dialogs)
    {
        _barcodes = barcodes; _dialogs = dialogs;
    }

    public Array Symbologies { get; } = Enum.GetValues(typeof(BarcodeSymbology));
    public Array ErrorCorrections { get; } = Enum.GetValues(typeof(QrErrorCorrection));

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsQr))] private BarcodeSymbology _selectedSymbology = BarcodeSymbology.Qr;
    [ObservableProperty] private QrErrorCorrection _selectedErrorCorrection = QrErrorCorrection.Medium;
    [ObservableProperty] private int _width = 400;
    [ObservableProperty] private int _height = 400;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPreview))] private BitmapSource? _preview;
    [ObservableProperty] private string _scanResult = string.Empty;
    [ObservableProperty] private bool _canCopyScan;

    public bool HasPreview => Preview is not null;
    public bool IsQr => SelectedSymbology == BarcodeSymbology.Qr;

    partial void OnSelectedSymbologyChanged(BarcodeSymbology value)
    {
        // Sensible default shapes: square for 2D codes, wide for linear codes.
        var square = value is BarcodeSymbology.Qr or BarcodeSymbology.DataMatrix or BarcodeSymbology.Aztec;
        Width = square ? 400 : 500;
        Height = square ? 400 : 150;
    }

    [RelayCommand]
    private Task GenerateAsync() => RunSafeAsync(() =>
    {
        var image = _barcodes.Generate(new BarcodeRequest(Text, SelectedSymbology, Width, Height, 4, SelectedErrorCorrection));
        Preview = BitmapConversion.ToBitmapSource(image);
        StatusMessage = $"Generated {SelectedSymbology} ({image.Width}x{image.Height}).";
        return Task.CompletedTask;
    });

    [RelayCommand]
    private Task SavePngAsync()
    {
        if (Preview is null) return Task.CompletedTask;
        var path = _dialogs.PickSaveFile("PNG image (*.png)|*.png", $"{SelectedSymbology}.png");
        if (path is null) return Task.CompletedTask;
        var image = Preview;
        return RunSafeAsync(() =>
        {
            BitmapConversion.SavePng(image, path);
            StatusMessage = "Image saved.";
            return Task.CompletedTask;
        });
    }

    [RelayCommand]
    private Task ScanImageAsync()
    {
        var path = _dialogs.PickOpenFile("Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif");
        if (path is null) return Task.CompletedTask;
        return RunSafeAsync(() =>
        {
            var result = _barcodes.Decode(BitmapConversion.LoadBgra(path));
            _decodedText = result?.Text;
            ScanResult = result is null ? "No barcode or QR code was found in this image." : $"[{result.Format}] {result.Text}";
            CanCopyScan = result is not null;
            return Task.CompletedTask;
        }, "Scanning...");
    }

    [RelayCommand]
    private void CopyScan()
    {
        if (_decodedText is not null) Clipboard.SetText(_decodedText);
    }
}
