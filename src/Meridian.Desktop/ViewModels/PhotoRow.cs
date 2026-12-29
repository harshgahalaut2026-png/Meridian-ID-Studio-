using System.Windows.Media;
using System.Windows.Media.Imaging;
using Meridian.Desktop.Helpers;

namespace Meridian.Desktop.ViewModels;

/// <summary>One line of the photo match list. The thumbnail is decoded only when the line is first shown.</summary>
public sealed class PhotoRow : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private readonly string? _file;
    private ImageSource? _thumbnail;
    private bool _loaded;

    public PhotoRow(string text, string? file) { Text = text; _file = file; }
    public string Text { get; }

    public ImageSource? Thumbnail
    {
        get
        {
            if (_loaded || _file is null) return _thumbnail;
            _loaded = true;
            _ = LoadAsync(_file);   // decoded off the window thread, so a slow network photo cannot freeze it
            return null;
        }
    }

    private async Task LoadAsync(string file)
    {
        _thumbnail = await Task.Run(() => Decode(file));
        OnPropertyChanged(nameof(Thumbnail));
    }

    private static ImageSource? Decode(string file)
    {
        try
        {
            SafeBitmap.CheckSize(file);
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(file, UriKind.Absolute);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 96;
            image.EndInit();
            image.Freeze();
            var upright = SafeBitmap.Upright(image, SafeBitmap.Orientation(file));
            if (!upright.IsFrozen) upright.Freeze();
            return upright;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Serilog.Log.Warning(ex, "Thumbnail failed"); return null; }
    }
}
