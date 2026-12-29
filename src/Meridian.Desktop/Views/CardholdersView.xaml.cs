using System.Windows;
using System.Windows.Controls;
using Meridian.Desktop.ViewModels;

namespace Meridian.Desktop.Views;

public partial class CardholdersView : UserControl
{
    public CardholdersView()
    {
        InitializeComponent();
        CardholdersViewModel? shown = null;   // DataContext may already be gone when the view unloads
        Loaded += (_, _) => { shown = DataContext as CardholdersViewModel; shown?.SetViewVisible(true); };
        Unloaded += (_, _) => shown?.SetViewVisible(false);
    }
}
