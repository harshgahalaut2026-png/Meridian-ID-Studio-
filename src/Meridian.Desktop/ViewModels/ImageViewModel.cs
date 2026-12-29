using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Core.Imaging;
using Meridian.Desktop.Helpers;
using Meridian.Desktop.Services;

namespace Meridian.Desktop.ViewModels;

public sealed partial class ImageViewModel : ViewModelBase
{
    private readonly IImageService _images;
    private readonly IDialogService _dialogs;
    private byte[]? _source;
    private byte[]? _result;

    public ImageViewModel(IImageService images, IDialogService dialogs)
    {
        _images = images; _dialogs = dialogs;
    }

    public int[] RotationOptions { get; } = { 0, 90, 180, 270 };
    public Array Formats { get; } = Enum.GetValues(typeof(ImageOutputFormat));

    [ObservableProperty] private BitmapSource? _originalPreview;
    [ObservableProperty] private BitmapSource? _resultPreview;
    [ObservableProperty] private string _infoText = "Open an image to begin.";
    [ObservableProperty] private int? _targetWidth;
    [ObservableProperty] private int? _targetHeight;
    [ObservableProperty] private bool _keepAspectRatio = true;
    [ObservableProperty] private int _rotation;
    [ObservableProperty] private bool _grayscale;
    [ObservableProperty] private ImageOutputFormat _format = ImageOutputFormat.Png;
    [ObservableProperty] private int _jpegQuality = 90;

    [RelayCommand]
    private Task OpenAsync()
    {
        var path = _dialogs.PickOpenFile("Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif");
        if (path is null) return Task.CompletedTask;
        return RunSafeAsync(async () =>
        {
            _source = await File.ReadAllBytesAsync(path);
            var info = _images.Inspect(_source);
            OriginalPreview = BitmapConversion.FromBytes(_source);
            ResultPreview = null; _result = null;
            InfoText = $"{Path.GetFileName(path)} - {info.Width} x {info.Height}px ({info.Format})";
        });
    }

    [RelayCommand]
    private Task ApplyAsync() => RunSafeAsync(() =>
    {
        if (_source is null) throw new InvalidOperationException("Open an image first.");
        _result = _images.Process(_source, new ImageEditRequest(TargetWidth, TargetHeight, KeepAspectRatio, Rotation, Grayscale, Format, JpegQuality));
        ResultPreview = BitmapConversion.FromBytes(_result);
        var info = _images.Inspect(_result);
        StatusMessage = $"Result: {info.Width} x {info.Height}px, {_result.Length / 1024.0:N1} KB.";
        return Task.CompletedTask;
    });

    [RelayCommand]
    private Task SaveAsync()
    {
        if (_result is null) return Task.CompletedTask;
        var jpeg = Format == ImageOutputFormat.Jpeg;
        var path = _dialogs.PickSaveFile(jpeg ? "JPEG image (*.jpg)|*.jpg" : "PNG image (*.png)|*.png", jpeg ? "image.jpg" : "image.png");
        if (path is null) return Task.CompletedTask;
        var bytes = _result;
        return RunSafeAsync(async () =>
        {
            await File.WriteAllBytesAsync(path, bytes);
            StatusMessage = "Image saved.";
        });
    }
}
