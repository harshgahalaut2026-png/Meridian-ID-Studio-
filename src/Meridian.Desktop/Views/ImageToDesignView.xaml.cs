using System.Windows;
using System.Windows.Controls;
using Meridian.Desktop.ViewModels;

namespace Meridian.Desktop.Views;

public partial class ImageToDesignView : UserControl
{
    public ImageToDesignView() => InitializeComponent();

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && DataContext is ImageToDesignViewModel vm)
            await vm.LoadFileAsync(files[0]);
    }

    private void OnStoreKey(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ImageToDesignViewModel vm) return;
        vm.SaveApiKey(KeyBox.Password);
        KeyBox.Clear();
    }
}
